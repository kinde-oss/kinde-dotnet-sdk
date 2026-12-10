using Kinde.Api.Flows;

namespace Kinde.Api.Models.Configuration
{
    public abstract class BaseAuthorizationConfiguration : IAuthorizationConfiguration
    {
        public BaseAuthorizationConfiguration()
        {

        }

        public BaseAuthorizationConfiguration(string clientId, string clientSecret, string grantType, string scope, string audience)
        {
            Audience = audience;
            ClientId = clientId;
            GrantType = grantType;
            Scope = scope;
            ClientSecret = clientSecret;
        }

        public bool IsCreateOrganization { get; set; }

        public string OrganizationId { get; set; }

        public string ClientId { get; set; }

        public string Audience { get; set; }

        public string ClientSecret { get; set; }

        public string Scope { get; set; }

        public string GrantType { get; set; }

        public string PlanInterest { get; set; }

        public string PricingTableKey { get; set; }

        /// <summary>
        /// The invitation_code from an organization invite link. When set, it is sent to Kinde
        /// on sign-in and sign-up so the user joins the organization they were invited to.
        /// </summary>
        public string InvitationCode { get; set; }

        public abstract IAuthorizationFlow CreateAuthorizationFlow(IApplicationConfiguration clientConfiguration);

        protected bool IsStateValid(string state)
        {
            return !string.IsNullOrEmpty(state) && state.Length > 10;
        }
    }
}
