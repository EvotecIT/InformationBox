# Information Box – Modern IT Self-Service for Windows

Build Information Box from source on Windows using the [Build & Run](#build--run) instructions below. No packaged releases are currently published on GitHub.

### Project Information
[![build](https://github.com/EvotecIT/InformationBox/actions/workflows/ci.yml/badge.svg)](https://github.com/EvotecIT/InformationBox/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/EvotecIT/InformationBox/branch/master/graph/badge.svg)](https://codecov.io/gh/EvotecIT/InformationBox)
[![top language](https://img.shields.io/github/languages/top/EvotecIT/InformationBox.svg)](https://github.com/EvotecIT/InformationBox)
[![code size](https://img.shields.io/github/languages/code-size/EvotecIT/InformationBox.svg)](https://github.com/EvotecIT/InformationBox)
[![license](https://img.shields.io/github/license/EvotecIT/InformationBox.svg)](https://github.com/EvotecIT/InformationBox)

### Author & Social
[![Twitter follow](https://img.shields.io/twitter/follow/PrzemyslawKlys.svg?label=Twitter%20%40PrzemyslawKlys&style=social)](https://twitter.com/PrzemyslawKlys)
[![Blog](https://img.shields.io/badge/Blog-evotec.xyz-2A6496.svg)](https://evotec.xyz/hub)
[![LinkedIn](https://img.shields.io/badge/LinkedIn-pklys-0077B5.svg?logo=LinkedIn)](https://www.linkedin.com/in/pklys)
[![Threads](https://img.shields.io/badge/Threads-@PrzemyslawKlys-000000.svg?logo=Threads&logoColor=White)](https://www.threads.net/@przemyslaw.klys)
[![Discord](https://img.shields.io/discord/508328927853281280?style=flat-square&label=discord%20chat)](https://evo.yt/discord)

Modern IT self-service desktop app for Windows. Shows device/account/network status, warns about password expiry, exposes tenant-aware quick links, and ships with built-in “Fix” actions for common end-user issues. Portable-friendly, multi-tenant, and themeable.

## Contents
- [Highlights](#highlights)
- [Application Tabs](#application-tabs)
- [Build & Run](#build--run)
- [Deployment](#deployment)
- [Configuration Overview](#configuration-overview)
- [Branding](#branding)
- [Layout & Placement](#layout--placement)
- [Feature Flags](#feature-flags)
- [Links, Zones, and Local Sites](#links-zones-and-local-sites)
- [Your Own Rows and Support Text](#your-own-rows-and-support-text)
- [Fix Actions](#fix-actions)
- [One-time passwords](#one-time-passwords)
- [Password Policy](#password-policy)
- [Tenant Overrides](#tenant-overrides)
- [Development & Tests](#development--tests)
- [License](#license)

## Highlights
- Cross-tenant status without embedded credentials: works with Graph when available, degrades gracefully offline/LDAP.
- Built-in dense mode (default) for compact UI; configurable window size/placement per tenant.
- **Troubleshoot** offers 29 built-in fixes for OneDrive, Teams, networking, Windows and diagnostics; 9 are marked as requiring administrator rights. Protected machine config can customize their presentation.
- Themeable (Auto/Light/Dark/Classic/Ocean/Forest/Sunset) with white-label branding.
- Placeholder support in fix commands (`{{SUPPORT_EMAIL}}`, `{{COMPANY_NAME}}`, `{{PRODUCT_NAME}}`).
- Points out problems such as a full disk, missing network or a waiting restart, with the fix next to each one.
- Lets users send IT a clear summary of the problem and what they already tried.
- Warns before a password expires, once a day and in the window, and keeps the status current while the app stays open.
- Deploys as an MSI with silent install, or as portable packages, from one build script.

## One-time passwords

The OTP tab stores TOTP and HOTP accounts in an encrypted vault bound to the current Windows
user through DPAPI. Use **Add** for a provider name, account label and Base32 secret, or
**Add QR** to scan a QR code already visible on your screen. **Pick region** limits the scan
area. Review the detected account before selecting **Add selected**; migration QR codes
import their accounts as one batch. QR previews contain the decoded symbol rather than a
copy of the surrounding desktop.

Codes stay hidden until you select **Show codes**. **Copy** works while they are hidden. A copied code is
left out of clipboard history and cloud clipboard, and is cleared after 30 seconds.

**Compact** shows one selected account; the list view shows all accounts. **Copy** computes
TOTP at the current time. For HOTP, it saves the next counter before copying the current
code. A clipboard failure after that save consumes the code; another Copy uses the next one.

The default vault is `%LocalAppData%\InformationBox\otp-vault.authimo`. The user settings
file records `otpVaultPath` and `otpCompactMode`. Keep a recovery method supplied by your
provider: copying this DPAPI vault to another Windows account does not make it usable there.

If another program changes the vault, Information Box rejects the stale save. Select
**Reload** before retrying. A vault that cannot be opened leaves the other tabs available
and is never silently replaced.

OTP functionality uses the [AuthIMO NuGet package](https://www.nuget.org/packages/AuthIMO),
another Evotec product. It is free to use as part of Information Box, with no separate agreement.
AuthIMO keeps its own proprietary license, so using the library in other software needs an agreement with
Evotec Services. Set `showOtp` to `false` to turn the tab off.

## Application Tabs

The main window has seven tabs:

| Tab | Contents |
| --- | --- |
| Status | Problems found on this computer with a button for each fix, password expiry, connection and IPv4 summaries, plus device and network details. |
| Health | Device health checks and their current results. |
| Account | Account identity details, identity source and a copyable user principal name. |
| OTP | Encrypted TOTP/HOTP accounts, QR import and code copying. |
| Network | Adapter and connection details, device overview and shortcuts to network settings. |
| Support | Your own support text, a form for asking IT for help, configured links, local sites for the current zone and support contacts. |
| Troubleshoot | Built-in fixes grouped by category, confirmation prompts and command results. Hidden when no fixes are visible. |

### Problems and help

The Status tab says what is wrong, what to do about it and offers the matching action or Windows settings page:

| Problem | When it appears |
| --- | --- |
| Almost full | Less than 5 GB free on the system drive, or less than 25 GB and under 10% |
| No network, no address or no internet | No connection, a self-assigned `169.254.x.x` address, or Windows reports no internet and no ping target answers |
| Restart needed | Windows has updates waiting for a restart, or hasn't restarted for 14 days |
| OneDrive not running | A work account is set up in OneDrive, but OneDrive isn't running |
| Old Intune check-in | An enrolled device last synced more than 14 days ago |

An action appears only when the user can run it. After an action finishes, the checks run again. Set `showHealth` to
`false` to turn off both the Health tab and these messages.

When the window is closed or in the background, a problem that lasts 10 minutes is announced once from the notification
area. Selecting the message opens the Status tab. Problems the user has already seen there are not announced, one that
comes and goes is announced at most once a day, and having no network at all is never announced. Set `notifyProblems` to
`false` to turn the messages off.

**Ask IT for help** on the Support tab adds the problems found, the actions tried since the app started and the main
device details to the user's description. The user can read all of it first. It never contains one-time password data.
**Copy summary** is always available. **Email IT** appears when `branding.supportEmail` is a valid address; it opens a
message in the default mail app and leaves sending to the user.

## Screenshots & Themes
The views below use fictional sample data.

- Main status view (default)

![Main status view](Assets/Images/InformationBox01.png)

- Troubleshoot tab

![Troubleshoot tab](Assets/Images/InformationBox02.png)

- Support links and contacts

![Support links and contacts](Assets/Images/InformationBox03.png)

The other tabs use the same sample profile:

![Health checks](Assets/Images/InformationBox05.png)

![Account information](Assets/Images/InformationBox-Account.png)

![Network information](Assets/Images/InformationBox-Network.png)

![One-time password view](Assets/Images/InformationBox-OTP.png)

### Theme Variants
- Forest theme

![Forest theme](Assets/Images/InformationBox01-Forest.png)
- Light theme
![Light theme](Assets/Images/InformationBox01-Light.png)
- Ocean theme
![Ocean theme](Assets/Images/InformationBox01-Ocean.png)
- Sunset theme
![Sunset theme](Assets/Images/InformationBox01-Sunset.png)

## Build & Run

```powershell
# Restore
dotnet restore

# Debug build
dotnet build InformationBox/InformationBox.csproj -c Debug

# Release publish (no MSIX)
dotnet publish InformationBox/InformationBox.csproj -c Release
```

## Deployment

The packages are built with [PSPublishModule](https://github.com/EvotecIT/PSPublishModule) 3.0.214 or newer and PowerShell 7:

```powershell
Install-Module PSPublishModule
./Build/Build-Project.ps1
```

| Output in `Artefacts/Packages` | Use | Needs .NET 10 Desktop Runtime? |
| --- | --- | --- |
| `Installer/InformationBox-win-x64-<version>.msi` | Installs for all users of a computer | No |
| `InformationBox-win-x64-SelfContained.zip` | Portable, extract and run | No |
| `InformationBox-win-x64-FrameworkDependent.zip` | Portable, much smaller | Yes |

The packages are not signed. Sign them with your own certificate if your application control policy requires it.

### Install the MSI

```powershell
msiexec /i InformationBox-win-x64-1.0.0.msi /qn
```

The MSI installs to `C:\Program Files\Evotec\InformationBox`, adds a Start menu shortcut and starts Information Box in the notification area when users sign in. Upgrades keep the folder and the startup choice.

| Property | Default | Meaning |
| --- | --- | --- |
| `AUTOSTART` | `1` | `0` installs without starting at sign-in |
| `INSTALLFOLDER` | Program Files | Installs to another folder |

In Intune, upload the MSI as a line-of-business app or wrap it as a Win32 app. With Group Policy, assign it to computers under **Software Installation**. Remove it with `msiexec /x InformationBox-win-x64-1.0.0.msi /qn`.

### Deploy your configuration

Copy [config.example.json](InformationBox/Assets/config.example.json), change it for your company and install it on each computer from an elevated prompt, or as SYSTEM from Intune or a startup script:

```powershell
powershell -ExecutionPolicy Bypass -File Install-Configuration.ps1 -Path config.json
```

[Install-Configuration.ps1](Deployment/Install-Configuration.ps1) is also included in every package. It copies the file to `C:\ProgramData\InformationBox` and sets the permissions Information Box requires. When `InformationBox.exe` is in the same folder, the script checks the file first and doesn't install one with mistakes. The configuration is kept when the MSI is upgraded or removed.

Once this file is in place, users can't replace it with `--config` or a file of their own.

### Check your configuration

```powershell
.\InformationBox.exe --check-config config.json | Out-Host
```

This lists misspelled settings, values of the wrong type and addresses that won't open, without showing a window. The exit code is `0` when the file is fine and `1` when it isn't. Leave out the path to check what a computer uses now, including policies. Run it as the user to include user policies.

A mistake affects only the setting it is in, and everything else still applies. Mistakes are also written to the log, and the **Configuration** row on the Status tab shows how many there are.

The example file refers to [config.schema.json](InformationBox/Assets/config.schema.json), so editors such as Visual Studio Code suggest settings and mark mistakes while you type.

### Enforce settings with Group Policy or Intune

The policy templates are in [Deployment/PolicyDefinitions](Deployment/PolicyDefinitions) and in the `PolicyDefinitions` folder of every package.

- **Group Policy:** copy the contents of `PolicyDefinitions` to the central store, `\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions`, or to `C:\Windows\PolicyDefinitions` on the computer where you edit policies. The settings appear under **Administrative Templates > Evotec > Information Box**.
- **Intune:** under **Devices > Manage devices > Configuration > Import ADMX**, import `InformationBox.admx` with `en-US\InformationBox.adml`. Then create a policy for **Windows 10 and later** with the profile type **Templates > Imported Administrative templates**. To import a newer version of the templates later, first delete the profiles that use them and the old import.

The most used settings have a policy of their own. **Company configuration (JSON)** takes a complete `config.json`, including links, zones and tenant overrides, so no script or file is needed.

- A policy wins over the configuration file, tenant overrides and the user's choices. Computer policies win over user policies.
- A policy changes only the settings it contains. Everything else still comes from the configuration file or the built-in defaults.
- Setting **Theme** also hides the theme list. Enable **Let users choose a theme** to use it only as the starting theme.
- `fixes` works in the protected configuration file and in computer policies.
- Changes apply the next time Information Box starts.

Policies are stored in `SOFTWARE\Policies\Evotec\InformationBox` under `HKLM` or `HKCU`. Other management tools can write there too. Each value is named after its setting, such as `branding.productName` or `featureFlags.showOtp`, and `Configuration` holds the JSON. Switches are `1` or `0`.

### Command line

| Option | Meaning |
| --- | --- |
| `--minimized` | Start in the notification area |
| `--config <path>` | Try this configuration file before the standard locations. On a computer with a company configuration, only when run as administrator |
| `--check-config [path]` | List mistakes in a configuration file, or in the configuration in use, and exit |

Only one copy runs per signed-in user. Starting it again opens the existing window. A copy started with **Run as administrator** runs next to the normal one.

## Configuration Overview
- Settings start with the built-in defaults from `Assets/config.default.json`. One configuration file changes the settings it contains, and policies are applied last.
- The first usable file is taken: `--config <path>` → `C:\ProgramData\InformationBox\config.json` → `%APPDATA%\InformationBox\config.json`. When the machine config is protected or a policy delivers a complete configuration, the other two are not read. An administrator can still try a file with `--config` from an elevated prompt.
- In `branding`, `layout`, `featureFlags`, `passwordPolicy`, `health`, `supportInfo` and `auth`, properties you leave out keep their value. Lists, such as `links`, are replaced as a whole.
- The machine config is accepted only when both the file and its directory are owned by Administrators, SYSTEM, or TrustedInstaller, grant write access only to those principals, and are not reparse points. An unprotected machine config is skipped entirely, and the reason is written to the log. [Install-Configuration.ps1](Deployment/Install-Configuration.ps1) sets these permissions. To do it yourself, provision the directory and file through an elevated deployment, remove inherited user write permissions, and grant ordinary users read access. Per-user UI customization belongs in `%APPDATA%\InformationBox\config.json`.
- User preferences (theme, etc.) persist in `%LOCALAPPDATA%\InformationBox\settings.json`.
- A property set to `null` is treated as if it were left out.
- Dense mode is the default; all layout options are configurable.
- Fix commands come from the built-in catalog. JSON cannot replace a command, change its `requiresAdmin` value, or add an executable fix. The elevation setting comes only from the embedded application default; runtime JSON cannot turn UAC prompts on. Presentation overrides for built-in fixes are accepted only from the protected machine config or a computer policy. Names, descriptions, confirmation text, and categories for administrator actions always come from the built-in catalog. Per-user config can customize the UI, but its `fixes` settings are ignored. Branding placeholders are expanded once as PowerShell literal values; tokens inside branding values remain data.

### Sample

[config.example.json](InformationBox/Assets/config.example.json) shows every section with sample values. Leave out anything you don't need. The built-in defaults contain no links, sites or contacts, so nothing made-up is shown to users.

## Branding

```json
"branding": {
  "productName": "Information Box",
  "companyName": "Evotec",
  "primaryColor": "#0050b3",
  "logo": "Assets/logo.png",
  "logoWidth": 0,
  "logoHeight": 40,
  "icon": "Assets/app.ico",
  "theme": "Auto",
  "supportEmail": "support@example.com"
}
```

| Property       | Default             | Notes                                       |
| -------------- | ------------------- | ------------------------------------------- |
| `productName`  | Information Box     | Window title / header text                  |
| `companyName`  |                     | Used in support emails                      |
| `primaryColor` | From the theme      | Accent color for selection and focus        |
| `logo`         |                     | PNG recommended; `logoWidth=0` auto-scales  |
| `logoHeight`   | 40                  | Height in px                                |
| `icon`         | Assets/app.ico      | Window/taskbar icon                         |
| `theme`        | Auto                | Auto/Light/Dark/Classic/Ocean/Forest/Sunset |
| `supportEmail` |                     | Used by email actions; hidden when empty    |

## Layout & Placement

```json
"layout": {
  "startMinimized": false,
  "defaultWidth": 700,
  "defaultHeight": 520,
  "horizontalAnchor": "Right",
  "verticalAnchor": "Bottom",
  "offsetX": 0,
  "offsetY": 0,
  "preferredCorner": "BottomRight",
  "multiMonitor": "Active",
  "trayOnly": false,
  "minimizeOnClose": true,
  "denseMode": true,
  "maxContentWidth": 0
}
```

| Property              | Default | Description                                      |
| --------------------- | ------- | ------------------------------------------------ |
| `startMinimized`      | false   | Start in the notification area                   |
| `defaultWidth`        | 700     | Initial window width                             |
| `defaultHeight`       | 520     | Initial window height                            |
| `horizontalAnchor`    | Right   | Left / Center / Right                            |
| `verticalAnchor`      | Bottom  | Top / Center / Bottom                            |
| `offsetX` / `offsetY` | 0       | Pixel offsets from anchor                        |
| `multiMonitor`        | Active  | Active (display with the pointer) / Primary      |
| `trayOnly`            | false   | Hide main window; run only from tray             |
| `minimizeOnClose`     | true    | Close/X hides to tray instead of exiting         |
| `denseMode`           | true    | Tighter padding/spacing                          |
| `maxContentWidth`     | 0       | Cap content width (0 = no cap)                   |

## Feature Flags

All flags are on by default.

| Property | Shows |
| --- | --- |
| `showLocalSites` | Local sites on the Support tab |
| `showHelp` | Links in the `Help` section |
| `showContacts` | Contacts on the Support tab |
| `showHealth` | Health tab, and problems on the Status tab |
| `notifyProblems` | A message from the notification area, once per problem |
| `showOtp` | OTP tab |
| `showThemePicker` | The theme list. When off, everyone gets the configured theme |

## Links, Zones, and Local Sites

```json
"links": [ { "name": "Create Ticket", "url": "https://helpdesk.example.com", "section": "Support", "visible": true, "order": 1 } ],
"zones": [ { "domain": "corp.example.com", "zone": "HQ" } ],
"localSites": [ { "label": "Intranet", "url": "https://intranet.example.com", "zone": "HQ", "visible": true, "order": 1 } ],
"contacts": [ { "label": "IT Service Desk", "email": "servicedesk@example.com", "phone": "+1-800-555-0100" } ]
```

- The zone comes from the domain of the user's sign-in name (`user@corp.example.com`), then from the Windows domain
  (`USERDNSDOMAIN`). The first domain with a match is used.
- An entry also covers its subdomains, and the most specific entry wins.
- The zone appears next to the computer name. When nothing matches it is hidden, and the log lists the domains that were checked.
- Local sites with a `zone` appear only in that zone. Those without one always appear.
- Link and Local Site destinations accept absolute `http://` and `https://` URLs without embedded credentials. File paths and other URI schemes are ignored.

## Your Own Rows and Support Text

```json
"zone": { "label": "Site", "registryKey": "HKLM\\SOFTWARE\\Contoso\\Device", "registryValue": "Site" },
"infoRows": [
  {
    "label": "Device type",
    "registryKey": "HKLM\\SOFTWARE\\Contoso\\Device",
    "registryValue": "Shared",
    "map": { "Yes": "Shared", "No": "Dedicated" },
    "fallback": "Dedicated"
  }
],
"supportInfo": { "title": "IT Service Desk", "text": "Open Monday to Friday.\nOutside these hours, call the emergency number." }
```

`infoRows` adds rows to the device card on the Status tab and to the summary sent to IT. Each row accepts:

| Property | Purpose |
| --- | --- |
| `label` | Caption of the row. Rows without one are ignored. |
| `registryKey`, `registryValue` | Registry value to read. The key starts with `HKLM\` or `HKCU\`. |
| `environmentVariable` | Environment variable to read. |
| `value` | Fixed text. |
| `map` | Friendly text for raw values. Values that aren't listed are shown as they are. |
| `fallback` | Text used when nothing was found. Without it, the row is hidden. |

The first source that has a value is used: registry, then environment variable, then `value`. Don't point a row at a
secret, because the user sees it and can send it to IT.

`zone` takes the same properties and is optional. A value found this way wins over `zones`, which helps where the domain
doesn't tell sites apart. `fallback` is used when no domain matches either, and `label` also adds the zone to the device card.

`supportInfo` shows a text of your own at the top of the Support tab. Use `\n` for a new line.

Changes to the configuration apply the next time the app starts.

## Fix Actions

Use a built-in action's `id` to change its order or visibility from a protected machine config or a computer policy. For actions that do not require administrator rights, you can also change the name, description, confirmation text, and category. Configured `command` and `requiresAdmin` values are ignored. Actions without a built-in `id` are not executed.

Elevation behavior:
- The default build does not trigger UAC prompts. Actions marked `requiresAdmin: true` can run only when Information Box itself is already running as administrator. Otherwise **Run** is disabled and the user is told to contact IT support.
- Runtime JSON cannot enable UAC prompts. A custom build can set `allowElevation` in the embedded `Assets/config.default.json` before compilation.
- The app invokes the system copy of Windows PowerShell for elevated actions. Output and errors remain in the separate PowerShell window until the user presses Enter; the Troubleshoot tab then records the exit status. Elevated output is not written to the invoking user's temporary directory.
- The embedded `allowElevation` setting controls prompts initiated by Information Box. The built-in SFC and DISM actions follow this setting.

Results and safety:
- An action stops at the first failed step and shows **Failed** with the error. It reports **Success** only when every required step worked.
- Outlook is asked to close so it can offer to save drafts. If it stays open, the action stops without force-closing it. Teams actions do force-close Teams and say so before they start.
- **Clear Office cache** requires Office apps to be closed. It renames the document cache to `OfficeFileCache.backup-<date>` because the cache can hold changes that have not been uploaded, and it leaves recoverable unsaved drafts alone. Delete the backup once everything has synced.

```json
"fixes": [
  {
    "id": "restart-onedrive",
    "name": "Restart OneDrive",
    "description": "Close and restart OneDrive sync client",
    "category": "OneDrive",
    "confirm": "OneDrive will be restarted. Continue?",
    "visible": true,
    "order": 1
  }
]
```

Built-ins (29 actions; 9 marked as requiring administrator rights in the catalog):

| ID | Description | Requires admin (catalog) |
| --- | --- | --- |
| restart-onedrive | Close and start OneDrive to fix simple sync glitches. | No |
| reset-onedrive | Reset OneDrive and re-sync files. | No |
| restart-teams | Close and restart Microsoft Teams. | No |
| reset-teams-cache | Clears Teams cache and local settings, then restarts Teams. | No |
| clear-edge-cache | Opens Edge cache clear dialog. | No |
| clear-chrome-cache | Opens Chrome cache clear dialog. | No |
| clear-firefox-cache | Opens Firefox cache clear dialog. | No |
| restart-outlook | Close and restart Microsoft Outlook. | No |
| clear-outlook-cache | Clears Outlook autocomplete suggestions and cached settings. | No |
| repair-outlook-teams-addin | Re-registers the Teams meeting add-in for Outlook. | No |
| clear-office-cache | Resets the Office document cache. Keeps a backup and unsaved drafts. | No |
| release-renew-ip | Releases and renews IP address from DHCP. | No |
| reset-vpn-adapter | Disables/enables VPN adapters to clear stale tunnels (requires admin). | Yes |
| test-connectivity | Tests network connectivity to common endpoints. | No |
| wsreset | Runs wsreset to clear Store cache. | No |
| restart-explorer | Restarts Windows Explorer (taskbar, desktop). | No |
| clear-temp-files | Removes temporary files from user profile. | No |
| collect-logs | Gather networking, device, and Azure AD status to a zip on Desktop. | No |
| email-logs | Collects logs to Desktop, copies path, and opens email to support. | No |
| flush-dns | Clears the DNS resolver cache (requires admin). | Yes |
| reset-winsock | Resets Winsock catalog (may require restart). | Yes |
| reset-network-stack | Full TCP/IP and Winsock reset (requires restart). | Yes |
| restart-print-spooler | Restarts the Windows Print Spooler service. | Yes |
| clear-print-queue | Clears all stuck print jobs. | Yes |
| sfc-scan | Runs SFC /scannow to repair system files. | Yes |
| dism-repair | Repairs Windows image using DISM. | Yes |
| check-windows-update | Opens Windows Update settings to check for updates. | No |
| gpupdate | Forces a user policy refresh (no elevation). | No |
| gpupdate-admin | Refreshes computer policies (typically requires admin). | Yes |

Placeholders used by built-in commands:
- `{{SUPPORT_EMAIL}}`
- `{{COMPANY_NAME}}`
- `{{PRODUCT_NAME}}`

Placeholders are replaced with PowerShell-safe single-quoted literals from the active branding config.

## Password Policy

```json
"passwordPolicy": {
  "onPremDays": 90,
  "cloudDays": 0,
  "notifyDays": 14,
  "changeUrl": "https://aka.ms/sspr"
}
```

| Property | Default | Meaning |
| --- | --- | --- |
| `onPremDays` | 90 | Maximum password age for Active Directory accounts, used only when the domain can't be reached |
| `cloudDays` | 90 | Maximum password age for cloud-only accounts. `0` means passwords don't expire |
| `notifyDays` | 14 | Warn once a day from this many days before expiry. `0` turns the warning off |
| `changeUrl` | | Adds a **Change password** button to the warning |

The expiry date comes from the domain whenever it can be reached, including fine-grained password policies. Otherwise it is calculated from the number of days above and shown as estimated.

## Tenant Overrides

```json
"tenantOverrides": {
  "tenant-guid-here": {
    "branding": { "productName": "Client Portal", "supportEmail": "support@client.com" },
    "layout": { "defaultWidth": 720, "denseMode": true }
  }
}
```

For `branding`, `layout`, `featureFlags`, `passwordPolicy`, `health`, `supportInfo` and `auth`, an override changes only the properties it lists. For everything else, such as `links`, it replaces the whole section.

## Technical Architecture

### Application Startup Flow

```mermaid
flowchart TD
    A[App.OnStartup] --> B[Load Configuration]
    B --> C[config.json from:<br/>built-in defaults → file → policies]
    C --> D[Detect Device Join State<br/>TenantInfoProvider]
    D --> E[Merge Tenant Overrides]
    E --> F[Load User Settings<br/>theme preferences]
    F --> G[Apply Theme<br/>Auto/Light/Dark/Custom]
    G --> H[Create MainWindow]
    H --> I[Load Cached Data<br/>instant display]
    I --> J[Choose Password Provider]
    J --> K{Entra joined +<br/>ClientId?}
    K -->|Yes| L[GraphPasswordAgeProvider<br/>Graph + LDAP hybrid]
    K -->|No| M[LdapPasswordAgeProvider<br/>On-prem AD only]
    L --> N[Fetch Live Data]
    M --> N
    N --> O[Update UI]
    O --> P[Save to Cache]

    style A fill:#4a90d9,color:#fff
    style D fill:#9c27b0,color:#fff
    style L fill:#28a745,color:#fff
    style M fill:#ffc107,color:#000
    style O fill:#28a745,color:#fff
```

### Authentication & Microsoft Graph Integration

#### Azure AD App Registration Setup

To enable Graph API integration for enhanced user profile and password status:

1. **Register Application** in the Microsoft Entra admin center > App registrations
2. **Configure Redirect URI**: Set "Public client/native" with URI:
   ```
   ms-appx-web://microsoft.aad.brokerplugin/{client-id}
   ```
3. **Enable Public Client**: Set "Allow public client flows" to **Yes**
4. **Add Permission**: Microsoft Graph > Delegated > `User.Read`
5. **Grant Admin Consent** (recommended for seamless deployment)
6. **Copy Client ID** to `config.json`:
   ```json
   { "auth": { "clientId": "YOUR-CLIENT-ID-HERE" } }
   ```

#### Authentication Flow

```mermaid
flowchart TD
    A[App Startup] --> B{Device Join State?}
    B -->|Not AAD Joined| C[LdapPasswordAgeProvider]
    B -->|AAD Joined| D{ClientId Configured?}
    D -->|No| C
    D -->|Yes| E[Create InteractiveBrowserCredential<br/>with WAM broker]
    E --> F{Device Type?}
    F -->|AAD-joined device| G[Silent SSO via<br/>Windows Account Manager]
    F -->|Non-joined device| H[Interactive browser<br/>sign-in]
    G --> I[GraphPasswordAgeProvider<br/>Hybrid Mode]
    H --> I
    C --> J[Query On-Prem AD<br/>via LDAP]

    style A fill:#4a90d9,color:#fff
    style I fill:#28a745,color:#fff
    style C fill:#ffc107,color:#000
    style J fill:#ffc107,color:#000
```

**Key Files:**
- `App.xaml.cs` - Entry point, provider selection (`ChoosePasswordProviderAsync`)
- `Services/GraphLiteClient.cs` - Lightweight Graph API client
- `Services/TenantInfoProvider.cs` - Device join detection

#### Security Model

| Aspect               | Implementation                                 |
| -------------------- | ---------------------------------------------- |
| **Permission Scope** | `User.Read` (delegated) - minimal privilege    |
| **Token Storage**    | Azure.Identity handles secure caching          |
| **Authentication**   | Public client flow (no secrets in code)        |
| **SSO**              | Windows Account Manager for AAD-joined devices |

### Password Expiration Detection

#### Provider Selection Logic

| Device State                 | Provider                   | Notes                         |
| ---------------------------- | -------------------------- | ----------------------------- |
| Azure AD Joined + ClientId   | `GraphPasswordAgeProvider` | Hybrid: Graph + LDAP fallback |
| Azure AD Joined, no ClientId | `LdapPasswordAgeProvider`  | On-prem only                  |
| Domain Joined only           | `LdapPasswordAgeProvider`  | On-prem only                  |
| Not joined                   | None                       | No password detection         |

#### Synced and cloud-only accounts

| Account | Expiry date |
| --- | --- |
| Synced from Active Directory | Read from the domain (`msDS-UserPasswordExpiryTimeComputed`). When the domain can't be reached, estimated from the last change in Microsoft Graph and `onPremDays`. |
| Cloud-only | Calculated from the last change in Microsoft Graph and `cloudDays`, or "Never expires" when the account has `DisablePasswordExpiration`. |

Synced accounts normally carry `DisablePasswordExpiration` in the cloud whatever Active Directory says, so that flag is ignored for them.

If a lookup fails, the last known status stays on screen and is marked as saved data. The status refreshes every hour and after the network changes. These refreshes never open a sign-in window.

### Device Join Detection

`TenantInfoProvider` uses multiple detection methods with automatic fallback:

```mermaid
flowchart TD
    A[GetTenantContext] --> B[Try NetGetAadJoinInformation<br/>netapi32.dll]
    B -->|Success| Z[Return TenantContext]
    B -->|Failed| C[Try DsregGetJoinInfo<br/>dsreg.dll]
    C -->|Success| Z
    C -->|Failed| D[Try dsregcmd.exe /status<br/>Parse output]
    D -->|Success| Z
    D -->|Failed| E[Try Registry<br/>HKLM\...\AzureAD\TenantInformation]
    E -->|Success| Z
    E -->|Failed| F[Try Domain.GetComputerDomain<br/>System.DirectoryServices]
    F -->|Success| Y[Return DomainJoined context]
    F -->|Failed| X[Return Unknown context]

    style A fill:#4a90d9,color:#fff
    style Z fill:#28a745,color:#fff
    style Y fill:#ffc107,color:#000
    style X fill:#dc3545,color:#fff
```

**Detection Methods (in priority order):**

| #   | Method     | API/Source                                          | Best For                    |
| --- | ---------- | --------------------------------------------------- | --------------------------- |
| 1   | Native API | `NetGetAadJoinInformation` (netapi32.dll)           | AAD-joined devices, fastest |
| 2   | dsreg.dll  | `DsregGetJoinInfo`                                  | Windows 10+ fallback        |
| 3   | dsregcmd   | Parse `/status` output                              | When DLLs unavailable       |
| 4   | Registry   | `HKLM\SOFTWARE\Microsoft\AzureAD\TenantInformation` | Persistent storage fallback |
| 5   | AD Domain  | `Domain.GetComputerDomain()`                        | Domain-only devices         |

**Join Types:**

| Type                  | Description          |
| --------------------- | -------------------- |
| `AzureAdJoined`       | Direct Azure AD join |
| `HybridAzureAdJoined` | Both AD and Azure AD |
| `DomainJoined`        | On-premises AD only  |
| `WorkplaceJoined`     | BYOD scenario        |

### Troubleshooting Command Execution

The `CommandRunner` service executes PowerShell commands with two execution modes:

```mermaid
flowchart TD
    subgraph Standard["Standard Execution (RunAsync)"]
        A1[Start PowerShell<br/>-NoProfile -ExecutionPolicy Bypass] --> A2[Redirect stdout/stderr]
        A2 --> A3[Real-time output<br/>via callback]
        A3 --> A4{Process completed?}
        A4 -->|Yes| A5[Return CommandResult]
        A4 -->|Timeout/Cancel| A6[Kill process tree]
        A6 --> A7[Return cancelled result]
    end

    subgraph Elevated["Elevated Execution (RunAsAdminAsync)"]
        B1[Start PowerShell<br/>Verb = runas] --> B2[UAC Prompt]
        B2 -->|Approved| B3[Execute command]
        B2 -->|Denied| B4[Return cancelled]
        B3 --> B5[Show output in<br/>PowerShell window]
        B5 --> B7[Return exit status]
    end

    style A1 fill:#4a90d9,color:#fff
    style B1 fill:#ffc107,color:#000
    style A5 fill:#28a745,color:#fff
    style B7 fill:#28a745,color:#fff
    style B4 fill:#dc3545,color:#fff
```

#### Standard Execution (`RunAsync`)
- Runs as current user (no elevation)
- Real-time output streaming via `onOutput` callback
- 5-minute timeout with cancellation support
- Process tree termination on cancel

#### Elevated Execution (`RunAsAdminAsync`)
- Triggers UAC prompt (`Verb = "runas"`)
- Output shown in a separate PowerShell window; the app records the exit status
- Graceful handling of UAC cancellation (error code 1223)

**Key File:** `Services/CommandRunner.cs`

### Log Location

```
%LOCALAPPDATA%\InformationBox\logs\log.txt
```

Contains: authentication events, provider selection, LDAP queries, command execution results.

## Development & Tests
- Target framework: `net10.0-windows` (WPF).
- Solution: `InformationBox.sln` (app) + `InformationBox.Tests` (xUnit).
- Run tests: `dotnet test InformationBox.Tests/InformationBox.Tests.csproj`.
- After changing a setting, update the schema: `$env:INFORMATIONBOX_UPDATE_SCHEMA = 1; dotnet test InformationBox.Tests --filter Schema_`, then clear the variable.
- CI: `.github/workflows/ci.yml` (restore, build, test, coverage; Codecov upload optional via `CODECOV_TOKEN` secret).

### Project layout
```
Build/                # package build script and settings
Deployment/           # configuration install script and policy templates
InformationBox/
├─ Assets/            # logo, icon, default and example config, config schema
├─ Config/            # strongly-typed config records & enums
├─ Services/          # Graph/LDAP/device helpers
├─ Themes/            # XAML theme resources
├─ UI/                # ViewModels, commands, components
├─ App.xaml           # app entry
└─ MainWindow.xaml    # main shell
```

## License

InformationBox is licensed under [AGPL-3.0](LICENSE). The AuthIMO library has its own license and is free to use as part of Information Box, as described [above](#one-time-passwords).
