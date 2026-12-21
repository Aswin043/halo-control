# Halo Control

Halo is a quick-settings widget for Windows 11 x64, built in C# with WPF and Windows system APIs. Hover at the top-right corner of any screen on your extended desktop to reveal it there. It hides again when you move away or click outside.

Halo's main widgets float separately with translucent surfaces. Each reveal takes one in-memory sample of the area behind Halo for a slight blur inside the widgets. The sample is discarded when Halo hides, and no background sampling runs while hidden. The widgets switch to a solid finish when Windows transparency effects are off or high contrast is on. System refresh timers also pause while hidden. Each reveal opens the main panel.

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
- **Studio effects** opens a camera preview in Halo, with background blur, eye contact, and automatic framing switches where the camera supports them. Use **Halo Camera** to send the processed feed to a video app.
- **Wi-Fi** lists and joins nearby networks from Halo. Click its icon to toggle the radio or its label to open the network list. Halo can reuse an existing Windows profile, join open networks, or accept the password for personal Wi-Fi. New connections use temporary profiles. Windows can require location permission to show nearby networks.
- **Media** controls the current Windows playback session when the player exposes controls.

Bluetooth connection times depend on the accessory and its Windows drivers. Some devices need Windows Bluetooth Settings to reconnect. Halo uses the installed Windows audio stack.

## Use Studio effects in Teams or Zoom

1. Extract the full release ZIP and run `Install Halo Camera.cmd` once. Approve the Windows administrator prompt to register the camera component.
2. In Halo, choose **Studio effects → Start camera preview → Use in calls**. Set the effects you want.
3. In your video app, choose **Halo Camera (Windows Virtual Camera)** as the camera. Reopen the app if it cached its camera list. Keep Halo running during the call.
4. To release the camera, choose **Stop camera** in Halo or right-click the Halo Camera icon in the taskbar notification area. The icon appears while Halo Camera is active and can be in the tray overflow. Sharing stays active when the widget hides, and Halo stops the camera when Windows locks or Halo exits.

Halo Camera carries video only. Keep your usual microphone selected in the meeting app. Video passes between Halo and the Windows camera service on the same PC. Windows manages the defaults for your physical camera. To remove the virtual camera component, run `Install-HaloCamera.ps1 -Uninstall`.

## Build from source

Build on Windows with the 64-bit .NET Framework compiler and a Windows 11 SDK with `Windows.winmd`. From the checkout, run:

```powershell
.\Build.ps1
```

The script writes `dist\Halo.exe`. It uses Windows SDK metadata and the .NET Framework already installed on the build machine.

Build the virtual-camera DLL using the Visual Studio x64 C++ tools and Windows 11 SDK:

```powershell
.\native\Build.ps1 -Destination (Resolve-Path .\dist) -SmokeTest
```

The test feeds a synthetic frame through the native Media Foundation source. It needs neither a webcam nor administrator access.

To run the layout smoke check, use the following from the checkout:

```powershell
$report = Join-Path $PWD 'test-results'
$test = Start-Process .\dist\Halo.exe -ArgumentList ('--smoke "' + $report + '"') -Wait -PassThru
Get-Content (Join-Path $report 'result.txt')
$test.ExitCode
```

Use `--native-smoke` in an unlocked desktop session to also check the acrylic window and click-away behavior. It briefly moves the pointer to its own test windows and restores it afterward.
