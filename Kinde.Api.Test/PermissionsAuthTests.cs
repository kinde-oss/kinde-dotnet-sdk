using System.Text;
using Kinde.Api.Client;
using Kinde.Api.Flows;
using Kinde.Api.Models.Tokens;
using Kinde.Api.Test.Mocks;
using Kinde.Api.Test.Mocks.Flows;
using Xunit;

namespace Kinde.Api.Test
{
    [Collection("Sequential")]
    public class PermissionsAuthTests
    {
        private class SignedInKindeClient : KindeClient
        {
            public SignedInKindeClient(IAuthorizationFlow flow) : base(new MockIdentityProviderConfiguration(), new HttpClient())
            {
                AuthorizationFlow = flow;
            }
        }

        private static string Base64Url(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        // Tokens are only read, never signature-checked, so an unsigned one is enough here.
        private static KindeClient CreateSignedInClient(string permissionsJson)
        {
            var header = Base64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}");
            var payload = Base64Url("{\"org_code\":\"org_123\",\"permissions\":" + permissionsJson + ",\"sub\":\"kp:123\"}");
            var token = new OauthToken { AccessToken = $"{header}.{payload}.", ExpiresIn = 3600 };
            return new SignedInKindeClient(new MockAuthorizationFlow(token));
        }

        [Fact]
        public async Task HasPermissionAsync_PermissionInToken_ReturnsTrue()
        {
            var client = CreateSignedInClient("[\"read:todos\",\"create:todos\"]");

            Assert.True(client.GetPermission("read:todos")!.Granted);
            Assert.True(await client.Auth.Permissions().HasPermissionAsync("read:todos"));
        }

        [Theory]
        [InlineData("[\"read:todos\",\"create:todos\"]")]
        [InlineData("[]")]
        [InlineData("null")]
        public async Task HasPermissionAsync_PermissionNotInToken_ReturnsFalse(string permissionsJson)
        {
            var client = CreateSignedInClient(permissionsJson);

            Assert.False(client.GetPermission("delete:todos")!.Granted);
            Assert.False(await client.Auth.Permissions().HasPermissionAsync("delete:todos"));
        }
    }
}
