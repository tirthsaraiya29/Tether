using System;
using System.Collections.Generic;

namespace Tether.Shared.Authorization;

public static class TrustConstants
{
    public const int CurrentCapabilityConsentVersion = 1;

    public static readonly IReadOnlySet<string> LegacySafeCapabilities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MEDIA",
            "NOTIFICATIONS",
            "LOCK"
        };
}
