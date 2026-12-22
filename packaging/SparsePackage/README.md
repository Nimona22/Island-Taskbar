# External-location development package

This development-only sparse package grants package identity to the existing
Win32 executable. It does not move the build output, change the recovery helper,
or turn the application into a packaged WinUI deployment.

## Register

Use Windows PowerShell 5.1 on Windows with the Windows SDK signing tools and the
Windows App Runtime 2.7 framework installed. Build the selected configuration
first, and close IslandTaskbar before changing registration:

```powershell
dotnet build IslandTaskbar.sln -c Release -p:Platform=x64
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\packaging\SparsePackage\Register-DevSparsePackage.ps1 -Configuration Release
.\src\IslandTaskbar\bin\x64\Release\net10.0-windows10.0.26100.0\IslandTaskbar.exe --music-only
```

`-Configuration Debug` selects the Debug output instead. A registration points
to exactly one output directory; re-register after switching configurations or
moving the checkout. Launch the EXE directly, not through package activation.
The executable manifest identity must match the package name, publisher, and
application ID. Unregistered direct launches remain supported.

Registration creates a 14-day, self-signed, non-CA code-signing certificate.
Trusting its public certificate in `LocalMachine\TrustedPeople` requires an
administrator/UAC confirmation. No root certificate is installed. The private
key is non-exportable and is deleted from the user certificate store after
signing; no PFX is created. Only this helper's saved certificate thumbprint is
used for cleanup, not every certificate sharing the publisher name.

The package, public certificate, staging files, and registration state are kept
under `%TEMP%\IslandTaskbar.SparsePkg\`, never in the checkout. The logo is copied
from `src/IslandTaskbar/Assets/PrototypeAlbum.png`. The manifest uses the `uap3`
namespace required for the `userNotificationListener` capability, alongside
restricted `runFullTrust`. The Windows App Runtime framework dependency and
bootstrapper's package-identity no-op option let the same EXE start with or
without sparse identity. The manifest's Windows 10 baseline does not change the
application's existing Windows 11 runtime support baseline.

## Live notification check

In safe mode, expand Taskbar Mode and click its clock. Grant notification access
if requested; if Windows already permits this package, no prompt is expected.
Verify the native Notifications and Calendar cards, then emit a local toast:

```powershell
[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
$state = Get-Content "$env:TEMP\IslandTaskbar.SparsePkg\state.json" -Raw | ConvertFrom-Json
$xml = [Windows.Data.Xml.Dom.XmlDocument]::new()
$xml.LoadXml('<toast><visual><binding template="ToastGeneric"><text>Island live notification</text><text>External-location identity verification.</text></binding></visual></toast>')
$toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
$toast.Tag = 'IslandVerification'
$toast.Group = 'IslandVerification'
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($state.Aumid).Show($toast)
```

Confirm the toast appears in the app's Notifications card. Dismiss removes the
selected Windows notification. **Clear all removes all notifications exposed by
the Windows listener, including other apps' notifications**, not only test
toasts. Use it only when that desktop-side effect is acceptable. No native
taskbar hiding or `--native-taskbar` launch is needed for verification.

## Restore the unpackaged baseline

Close IslandTaskbar, then run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\packaging\SparsePackage\Register-DevSparsePackage.ps1 -Unregister
```

This removes the current user's development package, its saved development
certificate trust, and the temporary workspace. Cleanup of machine certificate
trust may require UAC again. Build outputs remain untouched. Relaunching the EXE
then reports `RequiresPackageIdentity`; run unpackaged M4 regressions only after
unregistering. The registration is local development infrastructure, not a
production installer, update mechanism, or signing identity.
