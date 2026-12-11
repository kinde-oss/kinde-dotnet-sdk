using System.Net;
using System.Web;
using Kinde.Api.Client;
using Kinde.Api.Models.Configuration;
using Kinde.Api.Test.Mocks;
using Xunit;

namespace Kinde.Api.Test
{
    [Collection("Sequential")]
    public class AuthorizeUrlTests
    {
        private static async Task<System.Collections.Specialized.NameValueCollection> AuthorizeQuery(bool register, string invitationCode = null)
        {
            var handler = new RoutingHttpMessageHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri("https://test.domain.com/login");
                return response;
            });
            var client = new KindeClient(new MockIdentityProviderConfiguration(), new HttpClient(handler));
            var config = new AuthorizationCodeConfiguration("client_id", "openid", "secret", null, "https://test.test")
            {
                InvitationCode = invitationCode
            };

            if (register)
            {
                await client.Register(config);
            }
            else
            {
                await client.Authorize(config);
            }

            var request = Assert.Single(handler.Requests);
            Assert.Equal("/oauth2/auth", request.Uri.AbsolutePath);
            return HttpUtility.ParseQueryString(request.Uri.Query);
        }

        [Fact]
        public async Task Register_SendsPromptCreate()
        {
            var query = await AuthorizeQuery(register: true);

            Assert.Equal("create", query["prompt"]);
            Assert.Null(query["start_page"]);
        }

        [Fact]
        public async Task Authorize_DoesNotSendPrompt()
        {
            var query = await AuthorizeQuery(register: false);

            Assert.Null(query["prompt"]);
            Assert.Null(query["invitation_code"]);
            Assert.Null(query["is_invitation"]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task InvitationCode_IsSentToKinde(bool register)
        {
            var query = await AuthorizeQuery(register, invitationCode: " abc 123+test ");

            Assert.Equal("abc 123+test", query["invitation_code"]);
            Assert.Equal("true", query["is_invitation"]);
        }
    }
}
