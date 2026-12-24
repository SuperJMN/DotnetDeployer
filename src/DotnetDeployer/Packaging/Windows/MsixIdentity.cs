using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetProjectKit;

namespace DotnetDeployer.Packaging.Windows;

/// <summary>
/// What tells Windows which application a package is, who publishes it and which version it is.
/// </summary>
internal sealed partial record MsixIdentity(string Name, string Publisher, string PublisherDisplayName, string Version)
{
    // Windows only installs an unsigned package (Add-AppxPackage -AllowUnsigned) when its publisher has this field
    private const string UnsignedPublisherField = "OID.2.25.311729368913984317654407730594956997722=1";

    public static Result<MsixIdentity> Create(MsixConfig config, ApplicationInfo applicationInfo, Maybe<string> certificateSubject)
    {
        var publisherName = NotBlank(config.PublisherDisplayName)
            .Or(NotBlank(applicationInfo.Company?.Value))
            .Or(NotBlank(applicationInfo.Authors?.Value))
            .GetValueOrDefault(applicationInfo.DisplayName.Value);
        var publisher = NotBlank(config.Publisher)
            .Or(certificateSubject)
            .GetValueOrDefault($"CN={Unreserved(publisherName)}, {UnsignedPublisherField}");

        return EnsureStoreIdentity(config)
            .Bind(() => GetName(config, applicationInfo))
            .Bind(name => GetVersion(applicationInfo.Version.Value, config.Store)
                .Map(version => new MsixIdentity(name, publisher, publisherName, version)));
    }

    private static Result EnsureStoreIdentity(MsixConfig config)
    {
        if (!config.Store)
        {
            return Result.Success();
        }

        var missing = new[]
            {
                ("identityName", config.IdentityName),
                ("publisher", config.Publisher),
                ("publisherDisplayName", config.PublisherDisplayName)
            }
            .Where(setting => string.IsNullOrWhiteSpace(setting.Item2))
            .Select(setting => $"'msix.{setting.Item1}'")
            .ToList();

        return Result.FailureIf(missing.Count > 0, $"An MSIX for the Microsoft Store needs {string.Join(", ", missing)}. Copy the values from the product identity page of the application in Partner Center.")
            .Ensure(() => config.Signing is null, "An MSIX for the Microsoft Store cannot have 'msix.signing', because the Store signs it.");
    }

    private static Result<string> GetName(MsixConfig config, ApplicationInfo applicationInfo)
    {
        var configured = NotBlank(config.IdentityName);
        var name = configured.GetValueOrDefault(() => InvalidNameCharacters()
            .Replace(NotBlank(applicationInfo.ApplicationId?.Value).GetValueOrDefault(applicationInfo.AssemblyName.Value), "-")
            .Trim('.', '-'));

        return Result.SuccessIf(
            ValidName().IsMatch(name),
            name,
            $"'{name}' is not a valid MSIX identity name: it must have from 3 to 50 letters, digits, dots and dashes. Set a valid one in 'msix.identityName'.");
    }

    /// <summary>
    /// MSIX versions have four numbers. The Store reserves the last one, and does not accept 0 as the first one.
    /// </summary>
    private static Result<string> GetVersion(string version, bool store)
    {
        var numbers = version.Split('-', '+')[0].Split('.');
        var parts = numbers.Concat(Enumerable.Repeat("0", Math.Max(0, 4 - numbers.Length))).ToList();
        if (parts.Count != 4 || !parts.All(part => ushort.TryParse(part, out _)))
        {
            return Result.Failure<string>($"The version '{version}' cannot be an MSIX version, which has up to four numbers from 0 to 65535.");
        }

        var normalized = parts.Select(ushort.Parse).ToList();
        return Result.Success(string.Join('.', normalized))
            .Ensure(_ => !store || normalized[0] > 0, $"The Microsoft Store does not accept the version '{version}': it must be 1.0.0 or later.")
            .Ensure(_ => !store || normalized[3] == 0, $"The Microsoft Store does not accept the version '{version}': the fourth number must be 0.");
    }

    private static Maybe<string> NotBlank(string? value) => string.IsNullOrWhiteSpace(value) ? Maybe<string>.None : value.Trim();

    private static string Unreserved(string name) => ReservedInDistinguishedNames().Replace(name, " ").Trim();

    [GeneratedRegex("[^A-Za-z0-9.-]+")]
    private static partial Regex InvalidNameCharacters();

    [GeneratedRegex("^[A-Za-z0-9.-]{2,49}[A-Za-z0-9-]$")]
    private static partial Regex ValidName();

    [GeneratedRegex("[,+=\"<>#;\\\\\r\n]+")]
    private static partial Regex ReservedInDistinguishedNames();
}
