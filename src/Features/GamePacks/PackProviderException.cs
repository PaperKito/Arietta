using System;

namespace Arietta.Features.GamePacks;

public sealed class PackProviderException : InvalidOperationException
{

    public string Code { get; }

    public PackProviderException(string code, string message) : base(message)
    {
        Code = string.IsNullOrWhiteSpace(code) ? "provider_error" : code;
    }
}
