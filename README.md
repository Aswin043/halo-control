# Halo Control

Halo is a floating quick-settings widget for Windows 11 x64, built in C# with WPF and Windows system APIs. It stays on top, collapses to a small toggle, and folds away when you click outside it.

![Halo Control with sample device and battery data](docs/preview.png)

## Run Halo

1. Download the Windows x64 ZIP from [Releases](../../releases).
2. Extract it to a folder you want to keep and open `Halo.exe`.
3. To launch Halo automatically, open the widget’s options menu and enable **Open at sign-in**. Keep the executable at that location while startup is enabled. Use the same menu to turn startup off or exit Halo.

## Controls

- **Bluetooth** shows paired devices, scans for nearby devices, and can pair them. It can request a direct audio reconnect on supported headset drivers and shows playback and microphone availability separately.
- **Sound** adjusts volume and mute. Open its device panel to select the default output or microphone.
- **Display** adjusts brightness when Windows exposes a supported display control.
- **Airplane mode** changes the Windows radio mode. **Night light** toggles the current Windows display tint and keeps its configured schedule and strength.
- **Accessibility** has switches for Sticky Keys, Filter Keys, Toggle Keys, and Mouse Keys, plus direct buttons for Magnifier, the on-screen keyboard, and Narrator.
- **Studio effects** opens a camera preview in Halo, with background blur, eye contact, and automatic framing switches where the camera supports them. Start the preview to use the switches. Effects apply to Halo’s live camera session. Closing or collapsing the panel releases the camera. Systemwide defaults for other apps are managed by Windows.
- **Wi-Fi** toggles the radio. The network picker is available through Windows Settings.
- **Media** controls the current Windows playback session when the player exposes controls.

Bluetooth connection times depend on the accessory and its Windows drivers. Some devices need Windows Bluetooth Settings to reconnect. Halo uses the installed Windows audio stack.

## Build from source

Build on Windows with the 64-bit .NET Framework compiler and a Windows 11 SDK with `Windows.winmd`. From the checkout, run:

```powershell
.\Build.ps1
```

The script writes `dist\Halo.exe`. It uses Windows SDK metadata and the .NET Framework already installed on the build machine.

To run the layout smoke check, use the following from the checkout:

```powershell
$report = Join-Path $PWD 'test-results'
$test = Start-Process .\dist\Halo.exe -ArgumentList ('--smoke "' + $report + '"') -Wait -PassThru
Get-Content (Join-Path $report 'result.txt')
$test.ExitCode
```

Use `--native-smoke` in an unlocked desktop session to also check the acrylic window and click-away behavior. It briefly moves the pointer to its own test windows and restores it afterward.
