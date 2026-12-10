using Kinde.Api.Client;
using Kinde.Api.Accounts;
using Kinde.Api.Models.Tokens;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Kinde.Api.Auth
{
    /// <summary>
    /// Client for accessing entitlements functionality.
    /// This provides simplified access to user entitlements from the Kinde Accounts API.
    /// </summary>
    public class Entitlements : BaseAuth
    {
        private readonly KindeClient _client;
        private readonly IKindeAccountsClient _accountsClient;

        public Entitlements(KindeClient client, IKindeAccountsClient accountsClient, bool forceApi, ILogger logger = null) : base(forceApi, logger)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _accountsClient = accountsClient; // Can be null when ForceApi is false
        }

        /// <summary>
        /// Gets the KindeClient from the current context.
        /// </summary>
        /// <returns>The KindeClient instance if available</returns>
        protected override KindeClient GetClient()
        {
            return _client;
        }

        /// <summary>
        /// Gets an accounts client for API calls.
        /// </summary>
        /// <returns>An accounts client instance</returns>
        public override IKindeAccountsClient GetAccountsClient()
        {
            return _accountsClient;
        }

        /// <summary>
        /// Get all entitlements for the current user's organization.
        /// </summary>
        /// <returns>List of entitlement data maps</returns>
        public async Task<List<Dictionary<string, object>>> GetAllEntitlementsAsync()
        {
            try
            {
                var accountsClient = GetAccountsClient();
                if (accountsClient == null)
                {
                    _logger?.LogDebug("No accounts client available for entitlements retrieval");
                    return new List<Dictionary<string, object>>();
                }

                var response = await accountsClient.GetEntitlementsAsync();
                var entitlements = new List<Dictionary<string, object>>();

                    if (response?.Entitlements != null)
                    {
                        foreach (var entitlement in response.Entitlements)
                        {
                            entitlements.Add(ConvertEntitlementToMap(entitlement, response.OrgCode));
                        }
                    }

                _logger?.LogDebug("Retrieved {Count} entitlements", entitlements.Count);
                return entitlements;
            }
            catch (Exception e)
            {
                _logger?.LogError(e, "Error retrieving entitlements");
                return new List<Dictionary<string, object>>();
            }
        }

        /// <summary>
        /// Get a specific entitlement by key.
        /// </summary>
        /// <param name="key">The entitlement key to retrieve</param>
        /// <returns>Entitlement data map, or null if not found</returns>
        public async Task<Dictionary<string, object>?> GetEntitlementAsync(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                _logger?.LogWarning("Entitlement key cannot be null or empty");
                return null;
            }

            try
            {
                var accountsClient = GetAccountsClient();
                if (accountsClient == null)
                {
                    _logger?.LogDebug("No accounts client available for entitlement retrieval");
                    return null;
                }

                var response = await accountsClient.GetEntitlementAsync(key);
                if (response?.Entitlement != null)
                {
                    var entitlement = ConvertEntitlementToMap(response.Entitlement, response.OrgCode);
                    _logger?.LogDebug("Retrieved entitlement '{Key}'", key);
                    return entitlement;
                }

                _logger?.LogDebug("Entitlement '{Key}' not found", key);
                return null;
            }
            catch (Exception e)
            {
                _logger?.LogError(e, "Error retrieving entitlement '{Key}'", key);
                return null;
            }
        }

        /// <summary>
        /// Check if the user has a specific entitlement.
        /// The user has it when the Accounts API returns an entitlement for the key.
        /// </summary>
        /// <param name="entitlementKey">The entitlement key to check</param>
        /// <returns>True if the entitlement exists for the user, false otherwise (including when the lookup fails)</returns>
        public async Task<bool> HasEntitlementAsync(string entitlementKey)
        {
            var entitlement = await GetEntitlementAsync(entitlementKey);
            return entitlement != null;
        }

        /// <summary>
        /// Check if the user has any of the specified entitlements.
        /// </summary>
        /// <param name="entitlementKeys">The entitlement keys to check</param>
        /// <returns>True if the user has any of the entitlements, false otherwise</returns>
        public async Task<bool> HasAnyEntitlementAsync(IEnumerable<string> entitlementKeys)
        {
            if (entitlementKeys == null || !entitlementKeys.Any())
            {
                return false;
            }

            foreach (var key in entitlementKeys)
            {
                if (await HasEntitlementAsync(key))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Check if the user has all of the specified entitlements.
        /// </summary>
        /// <param name="entitlementKeys">The entitlement keys to check</param>
        /// <returns>True if the user has all of the entitlements, false otherwise</returns>
        public async Task<bool> HasAllEntitlementsAsync(IEnumerable<string> entitlementKeys)
        {
            if (entitlementKeys == null || !entitlementKeys.Any())
            {
                return false;
            }

            var results = await Task.WhenAll(entitlementKeys.Select(HasEntitlementAsync));
            return results.All(r => r);
        }

        /// <summary>
        /// Convert an entitlement from the Accounts API to a Dictionary for consistent API.
        /// </summary>
        private static Dictionary<string, object> ConvertEntitlementToMap(Kinde.Accounts.Model.Entities.Entitlement entitlement, string orgCode)
        {
            return BuildEntitlementMap(entitlement.Id, entitlement.FeatureKey, entitlement.FeatureName, entitlement.PriceName,
                entitlement.EntitlementLimitMax, entitlement.EntitlementLimitMin, entitlement.FixedCharge, entitlement.UnitAmount, orgCode);
        }

        /// <summary>
        /// Convert a single-entitlement lookup from the Accounts API to a Dictionary for consistent API.
        /// </summary>
        private static Dictionary<string, object> ConvertEntitlementToMap(Kinde.Accounts.Model.Entities.EntitlementDetail entitlement, string orgCode)
        {
            return BuildEntitlementMap(entitlement.Id, entitlement.FeatureKey, entitlement.FeatureName, entitlement.PriceName,
                entitlement.EntitlementLimitMax, entitlement.EntitlementLimitMin, entitlement.FixedCharge, entitlement.UnitAmount, orgCode);
        }

        private static Dictionary<string, object> BuildEntitlementMap(string id, string featureKey, string featureName, string priceName,
            int? limitMax, int? limitMin, int? fixedCharge, int? unitAmount, string orgCode)
        {
            var result = new Dictionary<string, object>();

            if (id != null) result["id"] = id;
            if (featureKey != null) result["key"] = featureKey;
            if (featureName != null) result["name"] = featureName;
            if (priceName != null) result["priceName"] = priceName;
            if (limitMax != null) result["limitMax"] = limitMax.Value;
            if (limitMin != null) result["limitMin"] = limitMin.Value;
            if (fixedCharge != null) result["fixedCharge"] = fixedCharge.Value;
            if (unitAmount != null) result["unitAmount"] = unitAmount.Value;
            if (orgCode != null) result["orgCode"] = orgCode;

            return result;
        }
    }
}
