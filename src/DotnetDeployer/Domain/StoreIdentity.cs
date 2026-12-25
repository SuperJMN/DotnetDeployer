namespace DotnetDeployer.Domain;

/// <summary>
/// What identifies a package in the Microsoft Store: the name reserved for its application, and its four-number version.
/// </summary>
public sealed record StoreIdentity(string Name, string Version);
