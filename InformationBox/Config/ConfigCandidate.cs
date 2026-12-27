namespace InformationBox.Config;

/// <summary>
/// Identifies an override file, whether it must be protected as machine-wide configuration and whether it was named on the command line.
/// </summary>
internal readonly record struct ConfigCandidate(string Path, bool RequiresProtectedAcl, bool IsExplicit = false);
