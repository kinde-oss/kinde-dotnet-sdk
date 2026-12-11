using Kinde.Accounts;
using Kinde.Accounts.Client;

namespace Kinde.Api.Auth
{
    /// <summary>
    /// Supplies the signed-in user's current access token to the Accounts API clients.
    /// The token is read on every call, so the clients can be created before sign-in
    /// and keep working after the token is refreshed.
    /// </summary>
    internal sealed class CurrentAccessTokenProvider : TokenProvider<BearerToken>
    {
        private readonly Func<string> _getAccessToken;

        public CurrentAccessTokenProvider(Func<string> getAccessToken) : base(new[] { new BearerToken(string.Empty) })
        {
            _getAccessToken = getAccessToken ?? throw new ArgumentNullException(nameof(getAccessToken));
        }

        internal override ValueTask<BearerToken> GetAsync(CancellationToken cancellation = default)
        {
            var accessToken = _getAccessToken();
            if (string.IsNullOrEmpty(accessToken))
            {
                throw new InvalidOperationException("No access token available for API calls");
            }

            return new ValueTask<BearerToken>(new BearerToken(accessToken));
        }
    }
}
