# PhoneCam

Use an Android phone (6.0 or newer) as a webcam for Windows, over a USB cable. No internet needed.

## 1. Build on GitHub
1. Create a new repository.
2. Upload everything inside this folder, including the `.github` folder.
3. Open the **Actions** tab and wait for **Build PhoneCam** to show a green tick.
4. Open that run and download **PhoneCam-Windows** (it already contains the APK).

## 2. Phone (one time)
1. Settings > About phone > tap **Build number** 7 times.
2. Settings > Developer options > turn on **USB debugging**.

## 3. Laptop
1. Extract PhoneCam-Windows.zip to a permanent folder, for example `C:\PhoneCam`.
2. Plug in the phone and run `PhoneCam.exe`.
3. On the phone tap **Allow** (USB debugging), then allow camera and microphone.
4. For Zoom / Meet: click **Install webcam (first time)**, tick **Turn webcam on**,
   restart the meeting app and choose **DirectShow Softcam** as the camera.

## Screen off
Start PhoneCam while the phone is unlocked, then press the power button. The camera keeps running.
If it stops on your phone, tap **Allow running with screen off** in the phone app.

## Notes
- Saved photos: `Pictures\PhoneCam`. Videos (AVI): `Videos\PhoneCam`.
- Phone microphone in Zoom / Meet: install VB-CABLE, choose "CABLE Input" under
  **Send phone mic to**, and choose "CABLE Output" as the microphone in Zoom.
- The webcam works in apps that read DirectShow cameras (Zoom, Chrome, Edge, OBS).
  It does not show in the Windows Camera app.
- Before moving or deleting the folder, click **Uninstall webcam**.
- After rebuilding, uninstall the old phone app or install the new APK over it by hand.
