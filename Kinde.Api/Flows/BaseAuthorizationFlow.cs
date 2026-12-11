using Kinde.Api.Client;
using Kinde.Api.Enums;
using Kinde.Api.Models.Configuration;
using Kinde.Api.Models.Tokens;
using Kinde.Api.Models.User;
using Kinde.Api.Models.Utils;
using Newtonsoft.Json;
using System.Reflection;
using System.Web;

namespace Kinde.Api.Flows
{
    public abstract class BaseAuthorizationFlow<TConfig> : IAuthorizationFlow, IDisposable where TConfig : IAuthorizationConfiguration
    {
        private readonly object _listeningLock = new object();
        private Timer? _pendingSignInTimer;
        private int _codeExchangeInProgress;
        private bool _expiryDue;
        private bool _disposed;

        protected HttpClient HttpClient { get; set; }
        protected CancellationTokenSource CancellationTokenSource { get; set; } = new CancellationTokenSource();
        public AuthorizationStates AuthorizationState { get; set; }
        public TConfig Configuration { get; private set; }
        public IApplicationConfiguration IdentityProviderConfiguration { get; private set; }
        public OauthToken? Token { get; protected set; } = null!;
        public KindeSSOUser User { get; protected set; }
        public virtual IUserActionResolver UserActionsResolver { get; init; } = new DefaultUserActionResolver();
        public virtual bool RequiresRedirection => true;

        public BaseAuthorizationFlow(IApplicationConfiguration identityProviderConfiguration, TConfig configuration)
        {
            Configuration = configuration;
            IdentityProviderConfiguration = identityProviderConfiguration;
        }

        protected virtual Dictionary<string, string> CreateBaseRequestParameters(bool register = false)
        {
            var parameters = new Dictionary<string, string>
            {
                { "client_id", Configuration.ClientId },
                { "scope", Configuration.Scope }
            };

            if (Configuration.IsCreateOrganization)
            {
                parameters.Add("is_create_org", "true");
            }

            if (!string.IsNullOrEmpty(Configuration.Audience))
            {
                parameters.Add("audience", Configuration.Audience);
            }

            if (!string.IsNullOrEmpty(Configuration.OrganizationId))
            {
                parameters.Add("org_code", Configuration.OrganizationId);
            }

            if (register)
            {
                parameters.Add("prompt", "create");

                if (!string.IsNullOrEmpty(Configuration.PlanInterest))
                {
                    parameters.Add("plan_interest", Configuration.PlanInterest);
                }

                if (!string.IsNullOrEmpty(Configuration.PricingTableKey))
                {
                    parameters.Add("pricing_table_key", Configuration.PricingTableKey);
                }
            }

            // Read from the base class so custom IAuthorizationConfiguration implementations keep compiling.
            var invitationCode = (Configuration as BaseAuthorizationConfiguration)?.InvitationCode?.Trim();
            if (!string.IsNullOrEmpty(invitationCode))
            {
                parameters.Add("invitation_code", invitationCode);
                parameters.Add("is_invitation", "true");
            }

            if (RequiresRedirection)
            {
                parameters.Add("redirect_uri", IdentityProviderConfiguration.ReplyUrl);
            }
            return parameters;
        }

        protected async virtual Task<AuthorizationStates> SendRequest(HttpClient httpClient, Dictionary<string, string> parameters)
        {
            if (RequiresRedirection)
            {
                var url = BuildUrl(IdentityProviderConfiguration.Domain + "/oauth2/auth", parameters);

                // Make HTTP request to validate the authorization URL
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                var response = await httpClient.SendAsync(request);

                // Check if the response is a redirect (which is expected for authorization flows)
                if (response.StatusCode == System.Net.HttpStatusCode.Redirect ||
                    response.StatusCode == System.Net.HttpStatusCode.Found)
                {
                    // Valid redirect response - proceed with setting up for user action
                    await UserActionsResolver.SetLoginUrl(url, ((IRedirectAuthorizationConfiguration)Configuration).State);
                    HttpClient = httpClient;
                    // Returns NonAuthorized if the flow was disposed while the request was in flight.
                    StartListeningForCode();
                    return AuthorizationState;
                }
                else
                {
                    // Invalid response - authorization failed
                    AuthorizationState = AuthorizationStates.NonAuthorized;
                    if (response.IsSuccessStatusCode)
                    {
                        // A success status here means something followed the redirect before we could read it.
                        throw new KindeAuthenticationException(
                            $"Authorization failed: expected a redirect from Kinde but received {(int)response.StatusCode} {response.StatusCode}. " +
                            "This usually means the HttpClient follows redirects automatically. " +
                            "Use KindeHttpClient, or an HttpClient whose handler has AllowAutoRedirect = false.",
                            response.StatusCode);
                    }
                    return AuthorizationState;
                }
            }
            else
            {
                await FetchToken(httpClient, parameters);
                AuthorizationState = AuthorizationStates.Authorized;
                return AuthorizationState;
            }
        }

        protected void CodeStore_ItemAdded(object? sender, ItemAddedEventArgs<string, string> e)
        {
            if (Configuration is IRedirectAuthorizationConfiguration)
            {
                if (e.Key != ((IRedirectAuthorizationConfiguration)Configuration).State) return;

                if (_disposed) return;

                // Ignore a duplicate callback while this sign-in is already exchanging its code.
                if (Interlocked.CompareExchange(ref _codeExchangeInProgress, 1, 0) != 0) return;

                try
                {
                    OnCodeReceived(HttpClient, e.Key, e.Value);

                    // The code store is shared by every client, so stop listening once this sign-in has its token.
                    // A failed exchange throws before this line, which keeps the sign-in listening so it can be retried.
                    StopListeningForCode();
                }
                finally
                {
                    Interlocked.Exchange(ref _codeExchangeInProgress, 0);

                    // The timeout passed while the exchange was running. If the exchange failed, end the sign-in now.
                    if (_expiryDue) ExpirePendingSignIn();
                }
            }
        }

        /// <summary>
        /// Marks the sign-in as waiting for the user and starts listening for its code. Stops again after
        /// <see cref="KindeClient.PendingSignInTimeout"/> if the user never comes back.
        /// </summary>
        private void StartListeningForCode()
        {
            lock (_listeningLock)
            {
                if (_disposed)
                {
                    AuthorizationState = AuthorizationStates.NonAuthorized;
                    return;
                }

                // Set the waiting state before the timer starts, so an immediate timeout cannot be overwritten.
                AuthorizationState = AuthorizationStates.UserActionsNeeded;
                _expiryDue = false;

                KindeClient.CodeStore.ItemAdded -= CodeStore_ItemAdded;
                KindeClient.CodeStore.ItemAdded += CodeStore_ItemAdded;

                _pendingSignInTimer?.Dispose();
                _pendingSignInTimer = new Timer(_ => ExpirePendingSignIn(), null, KindeClient.PendingSignInTimeout, Timeout.InfiniteTimeSpan);
            }
        }

        private void StopListeningForCode()
        {
            lock (_listeningLock)
            {
                KindeClient.CodeStore.ItemAdded -= CodeStore_ItemAdded;
                _pendingSignInTimer?.Dispose();
                _pendingSignInTimer = null;
                _expiryDue = false;
            }
        }

        // Internal so tests can trigger the timeout at an exact moment instead of waiting on the timer.
        internal void ExpirePendingSignIn()
        {
            lock (_listeningLock)
            {
                // A code arrived just as the timeout passed. Let that exchange finish; it expires the sign-in if it fails.
                if (Volatile.Read(ref _codeExchangeInProgress) != 0)
                {
                    _expiryDue = true;
                    return;
                }

                // Nothing to expire: the sign-in already finished, or was stopped.
                if (_pendingSignInTimer == null) return;

                StopListeningForCode();
                if (AuthorizationState == AuthorizationStates.UserActionsNeeded)
                {
                    AuthorizationState = AuthorizationStates.NonAuthorized;
                }
            }
        }

        /// <summary>
        /// Stops listening for a sign-in code and stops the background token renewal.
        /// A disposed flow never starts listening again and never completes a sign-in.
        /// </summary>
        public void Dispose()
        {
            lock (_listeningLock)
            {
                _disposed = true;
                StopListeningForCode();
            }
            CancellationTokenSource.Cancel();
        }

        public abstract void OnCodeReceived(HttpClient httpClient, string key, string value);

        protected virtual string BuildUrl(string baseUrl, Dictionary<string, string> parameters)
        {
            return baseUrl + "?" + string.Join("&", parameters.Select(x => HttpUtility.UrlEncode(x.Key) + "=" + HttpUtility.UrlEncode(x.Value)));
        }

        protected virtual FormUrlEncodedContent BuildContent(Dictionary<string, string> parameters)
        {
            string body = string.Join("&", parameters.Select(x => x.Key + "=" + x.Value));

            return new FormUrlEncodedContent(parameters);
        }

        public void AuthorizeRequest(HttpRequestMessage httpRequestMessage, HttpClient httpClient)
        {
            httpRequestMessage.Headers.TryAddWithoutValidation("cache-control", "no-cache");
            httpRequestMessage.Headers.TryAddWithoutValidation("User-Agent", "PostmanRuntime/7.29.2");
            httpRequestMessage.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ExecuteSync(GetOrRefreshToken(httpClient)));
        }

        public virtual Task<AuthorizationStates> Authorize(HttpClient httpClient, bool register = false)
        {
            throw new NotImplementedException("This method MUST be overriden in derived class");
        }

        public virtual async Task Logout(HttpClient httpClient)
        {
            AuthorizationState = AuthorizationStates.NonAuthorized;
            Token = null;
            StopListeningForCode();
            if (httpClient is KindeHttpClient)
            {
                ((KindeHttpClient)httpClient).Token = null;
            }
            await Task.CompletedTask;
        }

        protected async Task RunRenew(HttpClient client, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay((Token.ExpiresIn - 100) * 1000);
                await RenewInternal(client);
            }
        }

        protected async virtual Task RenewInternal(HttpClient client)
        {
            var parameters = new Dictionary<string, string>
            {
                { "client_id", Configuration.ClientId },
                { "grant_type", "refresh_token" },
                { "refresh_token", Token.RefreshToken },
                { "client_secret", Configuration.ClientSecret }
            };
            await FetchToken(client, parameters);
        }

        public async virtual Task Renew(HttpClient httpClient)
        {
            if (Token == null)
            {
                await Authorize(httpClient);
            }
            else
            {
                await RenewInternal(httpClient);
            }
        }

        protected void SendCode(HttpClient client, Dictionary<string, string> parameters)
        {
            ExecuteSync(FetchToken(client, parameters));
            if (_disposed)
            {
                // The client was disposed while the exchange was running, so do not sign it in.
                Token = null;
                return;
            }
            if (Token != null)
            {
                AuthorizationState = AuthorizationStates.Authorized;
                AddHeader(client, Token);
                User = KindeSSOUser.FromToken(this.Token);
                RunRenew(client, CancellationTokenSource.Token);
            }
        }

        private T ExecuteSync<T>(Task<T> task)
        {
            task.Wait();
            if (task.IsCompletedSuccessfully)
            {
                return task.Result;
            }
            else
            {
                throw task.Exception;
            }
        }

        protected virtual void AddHeader(HttpClient httpClient, OauthToken token)
        {
            HttpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token?.AccessToken);
        }

        protected async Task<OauthToken> FetchToken(HttpClient httpClient, Dictionary<string, string> parameters)
        {
            var request = BuildContent(parameters);

            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
            request.Headers.TryAddWithoutValidation("Kinde-SDK", $".NET/{version}");

            var response = await httpClient.PostAsync(IdentityProviderConfiguration.Domain + "/oauth2/token", request);
            var content = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode || string.IsNullOrEmpty(content))
            {
                throw new KindeAuthenticationException($"Invalid response from server. StatusCode: {response.StatusCode}", response.StatusCode, content);
            }

            Token = JsonConvert.DeserializeObject<OauthToken>(content);
            return Token;
        }

        public async Task<string> GetOrRefreshToken(HttpClient httpClient)
        {
            if (Token == null)
            {
                throw new KindeAuthenticationException("Please authorize first");
            }

            if (!Token.IsExpired)
            {
                return Token.AccessToken;
            }

            await RenewInternal(httpClient);
            return Token.AccessToken;
        }
    }
}