using System.Net;
using Kinde.Api.Client;
using Kinde.Api.Enums;
using Kinde.Api.Flows;
using Kinde.Api.Models.Configuration;
using Kinde.Api.Test.Mocks;
using Xunit;

namespace Kinde.Api.Test
{
    [Collection("Sequential")]
    public class ConcurrentSignInTests
    {
        private static HttpClient SignInHttpClient(HttpStatusCode authorizeStatus = HttpStatusCode.Redirect)
        {
            return new HttpClient(new RoutingHttpMessageHandler(request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    return RoutingHttpMessageHandler.Json("{\"access_token\":\"" + Guid.NewGuid() + "\",\"expires_in\":3600}");
                }

                var response = new HttpResponseMessage(authorizeStatus);
                if (authorizeStatus == HttpStatusCode.Redirect)
                {
                    response.Headers.Location = new Uri("https://test.domain.com/login");
                }
                return response;
            }));
        }

        private static AuthorizationCodeConfiguration NewSignIn()
        {
            return new AuthorizationCodeConfiguration("client_id", "openid", "secret", null, "https://test.test");
        }

        [Fact]
        public async Task OnCodeReceived_AnotherClientCreatedMidSignIn_StillCompletesSignIn()
        {
            var firstUser = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient());
            var firstSignIn = NewSignIn();
            await firstUser.Authorize(firstSignIn);
            Assert.Equal(AuthorizationStates.UserActionsNeeded, firstUser.AuthorizationState);

            // A second user arrives before the first user's callback comes back.
            var secondUser = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient());
            var secondSignIn = NewSignIn();
            await secondUser.Authorize(secondSignIn);

            KindeClient.OnCodeReceived("first_code", firstSignIn.State);

            Assert.Equal(AuthorizationStates.Authorized, firstUser.AuthorizationState);
            Assert.NotNull(firstUser.Token);
            Assert.Equal(AuthorizationStates.UserActionsNeeded, secondUser.AuthorizationState);

            KindeClient.OnCodeReceived("second_code", secondSignIn.State);

            Assert.Equal(AuthorizationStates.Authorized, secondUser.AuthorizationState);
            Assert.NotEqual(firstUser.Token.AccessToken, secondUser.Token.AccessToken);
        }

        [Fact]
        public async Task Authorize_HttpClientFollowedRedirect_ErrorPointsToKindeHttpClient()
        {
            var client = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient(HttpStatusCode.OK));

            var exception = await Assert.ThrowsAsync<KindeAuthenticationException>(() => client.Authorize(NewSignIn()));

            Assert.Contains("KindeHttpClient", exception.Message);
            Assert.Contains("AllowAutoRedirect", exception.Message);
            Assert.Equal(HttpStatusCode.OK, exception.StatusCode);
        }
    }
}
