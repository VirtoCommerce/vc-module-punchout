using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Punchout.Core.Models;

namespace VirtoCommerce.Punchout.Data.Services;

internal static class PunchoutConfigurationMatcher
{
    public static PunchoutConfiguration FindBySharedSecret(IEnumerable<PunchoutConfiguration> configurations, string sharedSecret)
    {
        if (sharedSecret.IsNullOrEmpty() || configurations is null)
        {
            return null;
        }

        var secret = Encoding.UTF8.GetBytes(sharedSecret);
        PunchoutConfiguration result = null;

        // Compare with every configuration, so the response time does not depend on the matched position
        foreach (var configuration in configurations.Where(x => !x.SharedSecret.IsNullOrEmpty()))
        {
            if (CryptographicOperations.FixedTimeEquals(secret, Encoding.UTF8.GetBytes(configuration.SharedSecret)))
            {
                result ??= configuration;
            }
        }

        return result;
    }
}
