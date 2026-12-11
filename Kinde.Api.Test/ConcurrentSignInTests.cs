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
        public async Task OnCodeReceived_TokenExchangeFailsOnce_CanBeRetried()
        {
            var tokenRequests = 0;
            var httpClient = new HttpClient(new RoutingHttpMessageHandler(request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    tokenRequests++;
                    return tokenRequests == 1
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("try later") }
                        : RoutingHttpMessageHandler.Json("{\"access_token\":\"token\",\"expires_in\":3600}");
                }

                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri("https://test.domain.com/login");
                return response;
            }));
            var client = new KindeClient(new MockIdentityProviderConfiguration(), httpClient);
            var signIn = NewSignIn();
            await client.Authorize(signIn);

            Assert.ThrowsAny<Exception>(() => KindeClient.OnCodeReceived("code", signIn.State));
            Assert.Null(client.Token);

            KindeClient.OnCodeReceived("code", signIn.State);

            Assert.Equal(2, tokenRequests);
            Assert.Equal(AuthorizationStates.Authorized, client.AuthorizationState);
            Assert.NotNull(client.Token);
        }

        [Fact]
        public async Task OnCodeReceived_AfterSignInCompleted_DoesNotExchangeAgain()
        {
            var tokenRequests = 0;
            var httpClient = new HttpClient(new RoutingHttpMessageHandler(request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    tokenRequests++;
                    return RoutingHttpMessageHandler.Json("{\"access_token\":\"token\",\"expires_in\":3600}");
                }

                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri("https://test.domain.com/login");
                return response;
            }));
            var client = new KindeClient(new MockIdentityProviderConfiguration(), httpClient);
            var signIn = NewSignIn();
            await client.Authorize(signIn);

            KindeClient.OnCodeReceived("code", signIn.State);
            KindeClient.OnCodeReceived("code", signIn.State);

            Assert.Equal(1, tokenRequests);
        }

        [Fact]
        public async Task OnCodeReceived_SignInAbandonedPastTimeout_IsIgnored()
        {
            var originalTimeout = KindeClient.PendingSignInTimeout;
            KindeClient.PendingSignInTimeout = TimeSpan.FromMilliseconds(50);
            try
            {
                var client = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient());
                var signIn = NewSignIn();
                await client.Authorize(signIn);

                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (client.AuthorizationState == AuthorizationStates.UserActionsNeeded && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                }

                KindeClient.OnCodeReceived("late_code", signIn.State);

                Assert.Equal(AuthorizationStates.NonAuthorized, client.AuthorizationState);
                Assert.Null(client.Token);
            }
            finally
            {
                KindeClient.PendingSignInTimeout = originalTimeout;
            }
        }

        [Fact]
        public async Task OnCodeReceived_ClientDisposedMidSignIn_IsIgnored()
        {
            var client = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient());
            var signIn = NewSignIn();
            await client.Authorize(signIn);

            client.Dispose();
            KindeClient.OnCodeReceived("code", signIn.State);

            Assert.Null(client.Token);
        }

        [Fact]
        public async Task OnCodeReceived_SignInReplacedByNewOne_OldSignInIsIgnored()
        {
            var client = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient());
            var abandonedSignIn = NewSignIn();
            await client.Authorize(abandonedSignIn);
            var currentSignIn = NewSignIn();
            await client.Authorize(currentSignIn);

            KindeClient.OnCodeReceived("old_code", abandonedSignIn.State);
            Assert.Null(client.Token);

            KindeClient.OnCodeReceived("new_code", currentSignIn.State);
            Assert.Equal(AuthorizationStates.Authorized, client.AuthorizationState);
        }

        private static HttpResponseMessage RedirectToLogin()
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://test.domain.com/login");
            return response;
        }

        [Fact]
        public async Task Authorize_TimeoutIsZero_SignInEndsUpExpiredNotPending()
        {
            var originalTimeout = KindeClient.PendingSignInTimeout;
            KindeClient.PendingSignInTimeout = TimeSpan.Zero;
            try
            {
                var client = new KindeClient(new MockIdentityProviderConfiguration(), SignInHttpClient());
                var signIn = NewSignIn();
                try
                {
                    await client.Authorize(signIn);
                }
                catch (KindeAuthenticationException)
                {
                    // Expected when the timeout wins the race with Authorize returning.
                }

                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (client.AuthorizationState == AuthorizationStates.UserActionsNeeded && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                }

                Assert.Equal(AuthorizationStates.NonAuthorized, client.AuthorizationState);
                KindeClient.OnCodeReceived("code", signIn.State);
                Assert.Null(client.Token);
            }
            finally
            {
                KindeClient.PendingSignInTimeout = originalTimeout;
            }
        }

        private class ExposedFlowKindeClient : KindeClient
        {
            public ExposedFlowKindeClient(HttpClient httpClient) : base(new MockIdentityProviderConfiguration(), httpClient)
            {
            }

            public BaseAuthorizationFlow<AuthorizationCodeConfiguration> Flow => (BaseAuthorizationFlow<AuthorizationCodeConfiguration>)AuthorizationFlow;
        }

        [Fact]
        public async Task OnCodeReceived_TimeoutPassesDuringFailedExchange_SignInExpires()
        {
            ExposedFlowKindeClient client = null;
            var tokenRequests = 0;
            var httpClient = new HttpClient(new RoutingHttpMessageHandler(request =>
            {
                if (request.Method != HttpMethod.Post) return RedirectToLogin();

                tokenRequests++;
                // The timeout passes while the exchange is running, and then the exchange fails.
                client.Flow.ExpirePendingSignIn();
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("try later") };
            }));
            client = new ExposedFlowKindeClient(httpClient);
            var signIn = NewSignIn();
            await client.Authorize(signIn);

            Assert.ThrowsAny<Exception>(() => KindeClient.OnCodeReceived("code", signIn.State));

            Assert.Equal(AuthorizationStates.NonAuthorized, client.AuthorizationState);
            KindeClient.OnCodeReceived("code", signIn.State);
            Assert.Equal(1, tokenRequests);
        }

        [Fact]
        public async Task Authorize_ClientDisposedWhileRequestInFlight_DoesNotStartListening()
        {
            KindeClient client = null;
            var tokenRequests = 0;
            var httpClient = new HttpClient(new RoutingHttpMessageHandler(request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    tokenRequests++;
                    return RoutingHttpMessageHandler.Json("{\"access_token\":\"token\",\"expires_in\":3600}");
                }

                client.Dispose();
                return RedirectToLogin();
            }));
            client = new KindeClient(new MockIdentityProviderConfiguration(), httpClient);
            var signIn = NewSignIn();

            await Assert.ThrowsAsync<KindeAuthenticationException>(() => client.Authorize(signIn));
            KindeClient.OnCodeReceived("code", signIn.State);

            Assert.Equal(0, tokenRequests);
            Assert.Equal(AuthorizationStates.NonAuthorized, client.AuthorizationState);
            Assert.Null(client.Token);
        }

        [Fact]
        public async Task OnCodeReceived_ClientDisposedDuringExchange_DoesNotSignIn()
        {
            KindeClient client = null;
            var httpClient = new HttpClient(new RoutingHttpMessageHandler(request =>
            {
                if (request.Method != HttpMethod.Post) return RedirectToLogin();

                client.Dispose();
                return RoutingHttpMessageHandler.Json("{\"access_token\":\"token\",\"expires_in\":3600}");
            }));
            client = new KindeClient(new MockIdentityProviderConfiguration(), httpClient);
            var signIn = NewSignIn();
            await client.Authorize(signIn);

            KindeClient.OnCodeReceived("code", signIn.State);

            Assert.Null(client.Token);
            Assert.NotEqual(AuthorizationStates.Authorized, client.AuthorizationState);
            Assert.Null(httpClient.DefaultRequestHeaders.Authorization);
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
