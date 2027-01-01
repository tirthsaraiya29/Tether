using System;

namespace Tether.Shared.Protocol;

public static class ProtocolVersion
{
    public const string Current = "3.0";

    public static bool IsSupported(string? version) =>
        string.Equals(version, Current, StringComparison.Ordinal);
}
