using Kinde.Api.Client;
using Kinde.Api.Flows;
using Kinde.Api.Models.Configuration;
using Kinde.Api.Models.Tokens;
using Kinde.Api.Test.Mocks;
using Kinde.Api.Test.Mocks.Flows;
using Xunit;

namespace Kinde.Api.Test
{
    [Collection("Sequential")]
    public class ForceApiTests
    {
        private const string Domain = "https://test.domain.com";

        private const string PermissionsJson =
            "{\"data\":{\"org_code\":\"org_123\",\"permissions\":[{\"id\":\"1\",\"name\":\"Read todos\",\"key\":\"read:todos\"}]},\"metadata\":{\"has_more\":false}}";

        private const string EntitlementsJson =
            "{\"data\":{\"org_code\":\"org_123\",\"plans\":[],\"entitlements\":[{\"id\":\"ent_1\",\"fixed_charge\":35,\"price_name\":\"Pro gym\",\"unit_amount\":null,\"feature_key\":\"base_price\",\"feature_name\":\"Pro Gym\",\"entitlement_limit_max\":null,\"entitlement_limit_min\":null}]},\"metadata\":{\"has_more\":false}}";

        private class TestKindeClient : KindeClient
        {
            public TestKindeClient(HttpClient httpClient) : base(new ApplicationConfiguration(Domain, Domain + "/callback", Domain, forceApi: true), httpClient)
            {
            }

            public void SignIn(string accessToken)
            {
                AuthorizationFlow = new MockAuthorizationFlow(new OauthToken { AccessToken = accessToken, ExpiresIn = 3600 });
            }
        }

        private static RoutingHttpMessageHandler AccountsApiHandler()
        {
            return new RoutingHttpMessageHandler(request =>
                request.RequestUri.AbsolutePath.EndsWith("/entitlements")
                    ? RoutingHttpMessageHandler.Json(EntitlementsJson)
                    : RoutingHttpMessageHandler.Json(PermissionsJson));
        }

        [Fact]
        public void Constructor_ForceApiBeforeSignIn_DoesNotThrow()
        {
            var client = new TestKindeClient(new HttpClient(AccountsApiHandler()));

            Assert.NotNull(client.Auth);
            Assert.NotNull(client.Auth.GetAccountsClient());
        }

        [Fact]
        public async Task HasPermissionAsync_ForceApiNotSignedIn_ReturnsFalseWithoutCallingApi()
        {
            var handler = AccountsApiHandler();
            var client = new TestKindeClient(new HttpClient(handler));

            Assert.False(await client.Auth.Permissions().HasPermissionAsync("read:todos"));
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task HasPermissionAsync_ForceApi_AsksAccountsApiOnKindeDomain()
        {
            var handler = AccountsApiHandler();
            var client = new TestKindeClient(new HttpClient(handler));
            client.SignIn("first_token");

            Assert.True(await client.Auth.Permissions().HasPermissionAsync("read:todos"));
            Assert.False(await client.Auth.Permissions().HasPermissionAsync("delete:todos"));

            Assert.Equal(2, handler.Requests.Count);
            Assert.All(handler.Requests, r =>
            {
                Assert.Equal(Domain + "/account_api/v1/permissions", r.Uri.GetLeftPart(UriPartial.Path));
                Assert.Equal("Bearer first_token", r.Authorization);
            });
        }

        [Fact]
        public async Task HasPermissionAsync_ForceApiAfterTokenChange_UsesCurrentToken()
        {
            var handler = AccountsApiHandler();
            var client = new TestKindeClient(new HttpClient(handler));
            client.SignIn("first_token");
            await client.Auth.Permissions().HasPermissionAsync("read:todos");

            client.SignIn("second_token");
            await client.Auth.Permissions().HasPermissionAsync("read:todos");

            Assert.Equal("Bearer first_token", handler.Requests[0].Authorization);
            Assert.Equal("Bearer second_token", handler.Requests[1].Authorization);
        }

        [Fact]
        public async Task GetAllEntitlementsAsync_ForceApi_ReturnsEntitlements()
        {
            var handler = AccountsApiHandler();
            var client = new TestKindeClient(new HttpClient(handler));
            client.SignIn("first_token");

            var entitlements = await client.Auth.Entitlements().GetAllEntitlementsAsync();

            var entitlement = Assert.Single(entitlements);
            Assert.Equal("base_price", entitlement["key"]);
            Assert.Equal("Pro Gym", entitlement["name"]);
            Assert.Equal(35, entitlement["fixedCharge"]);
            Assert.Equal("org_123", entitlement["orgCode"]);
            Assert.Equal(Domain + "/account_api/v1/entitlements", handler.Requests.Single().Uri.GetLeftPart(UriPartial.Path));
        }

        [Fact]
        public async Task GetEntitlementAsync_ForceApi_ReturnsEntitlement()
        {
            var handler = new RoutingHttpMessageHandler(_ => RoutingHttpMessageHandler.Json(
                "{\"data\":{\"org_code\":\"org_123\",\"entitlement\":{\"id\":\"ent_1\",\"fixed_charge\":35,\"price_name\":\"Pro gym\",\"unit_amount\":null,\"feature_key\":\"base_price\",\"feature_name\":\"Pro Gym\",\"entitlement_limit_max\":10,\"entitlement_limit_min\":null}},\"metadata\":{}}"));
            var client = new TestKindeClient(new HttpClient(handler));
            client.SignIn("first_token");

            var entitlement = await client.Auth.Entitlements().GetEntitlementAsync("base_price");

            Assert.NotNull(entitlement);
            Assert.Equal("base_price", entitlement["key"]);
            Assert.Equal(10, entitlement["limitMax"]);
        }

        private const string EntitlementJson =
            "{\"data\":{\"org_code\":\"org_123\",\"entitlement\":{\"id\":\"ent_1\",\"fixed_charge\":35,\"price_name\":\"Pro gym\",\"unit_amount\":null,\"feature_key\":\"base_price\",\"feature_name\":\"Pro Gym\",\"entitlement_limit_max\":10,\"entitlement_limit_min\":null}},\"metadata\":{}}";

        private static TestKindeClient ClientWithOnlyBasePriceEntitlement()
        {
            var handler = new RoutingHttpMessageHandler(request =>
                request.RequestUri.AbsolutePath == "/account_api/v1/entitlement/base_price"
                    ? RoutingHttpMessageHandler.Json(EntitlementJson)
                    : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            var client = new TestKindeClient(new HttpClient(handler));
            client.SignIn("first_token");
            return client;
        }

        [Fact]
        public async Task HasEntitlementAsync_EntitlementExists_ReturnsTrue()
        {
            var client = ClientWithOnlyBasePriceEntitlement();

            Assert.True(await client.Auth.Entitlements().HasEntitlementAsync("base_price"));
            Assert.True(await client.Auth.Entitlements().HasAnyEntitlementAsync(new[] { "missing", "base_price" }));
        }

        [Fact]
        public async Task HasEntitlementAsync_EntitlementMissing_ReturnsFalse()
        {
            var client = ClientWithOnlyBasePriceEntitlement();

            Assert.False(await client.Auth.Entitlements().HasEntitlementAsync("missing"));
            Assert.False(await client.Auth.Entitlements().HasAllEntitlementsAsync(new[] { "base_price", "missing" }));
        }
    }
}
