using InformationBox.Services;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Password status and, when Microsoft Graph answered, the online identity.
/// </summary>
internal sealed record StatusLookupResult(PasswordAgeResult Password, UserIdentity? Identity);
