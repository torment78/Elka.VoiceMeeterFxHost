# Reworked Remote API v1: local verification

Scope: Windows Reworked x64, local development build. No release, real mixer connection, physical Android client, firewall rule or modification to the audio callback. These are short isolated test results, **not** acceptance of live audio, LAN latency or third-party editor compatibility.

## Run locally

From the repository root, with the project's Windows/Visual Studio SDKs and VST prerequisites:

```powershell
dotnet build Elka.VoiceMeeterFxHost.sln -c Reworked -p:Platform=x64 -p:ElkaCreateReleaseArtifacts=false -p:ElkaUploadGitHubRelease=false
dotnet run --project tests/RoutingCanvasInteractionChecks -c Reworked -- --remote
dotnet run --project tests/RoutingCanvasInteractionChecks -c Reworked -- --reworked
dotnet run --project tests/RoutingCanvasInteractionChecks -c Reworked
dotnet run --project tests/NativeWorkerChecks -c Reworked -- artifacts/native-reworked/Release/Elka.PluginWorker.exe artifacts/native-reworked/Release/NativeWorkerProbeVst.dll --reworked --stream
```

Build the NativeWorkerProbeVst CMake target in artifacts/native-reworked (Release) before the last command if it is not already there. For an installed VST3 replace the test DLL path with its quoted native identifier and append `--vendor --format VST3`. Append `--60fps` for a six-second high-rate sample. Add `--parked` to test a hidden editor, and optionally `--preview` to write received JPEGs 1 and 15 to the test output folder. The stream test opens real temporary editor windows, never the desktop or a live host. Do not use an active user's plugin session.

## Tablet input retest

- Reworked x64: 179 isolated Reworked checks and 29 remote checks passed. With the dispatcher held busy, ten queued writes in a single parameter gesture became one final write. Begin/end and subsequent standalone writes stayed ordered. Both requests in a rejected batch received errors. A second subscriber continued receiving updates during the gesture.
- With a deliberately slow synthetic editor in the worker, eleven moves became the first and last moves, followed by release at the final coordinate. The hidden-editor checks passed over JPEG and H.264 (392 checks per run).
- This tests the host on loopback, not end-to-end latency or vendor-specific knob behavior on the physical tablet.

## Earlier observations

- Reworked solution built with zero warnings and errors. The Reworked-only native option uses a separate CMake tree. No changes to the sample loop, routing, sidechain engine, plugin DSP, audio format or original remote pipe protocol.
- The full RoutingCanvasInteractionChecks regression suite passed. The separate Reworked suite passed 117 checks, including reopening an unwired VST at its saved position, removing a deleted VST and keeping staged processors out of the live routing graph.
- Loopback protocol: 20 checks including JPEG compatibility, H.264 negotiation, codec rejection, decoder startup, unicast, no FX disclosure, occupied port, unauthenticated rejection, stale session rejection, one-time pairing, persistent host identity/certificate, credential reconnect, heartbeat, oversized frames, revocation and orderly shutdown. Existing pairing records without new fields default to no extra prompt and hidden editors. The optional prompt preference persists independently per device.
- WPF/graph: real strip/bus windows and the local chain pipe using temporary settings and no native mixer. Standard/Banana/Potato sizes; identical labels distinguished by UUID; separate bus and sidechain membership; group member ordering; disconnect and stale ID handling; placement file reload, second row, manual return and reset. Two independently paired TLS clients exercised real subscriptions and dispatch with a test parameter backend. An edit reached the second client without echo; both received a rename. A 64-value change produced one batch; an unchanged sample produced none.
- Native helper: synthetic test VST, 392 checks with hidden editor. Gesture and one-shot commands changed offline sample gain; state round trips, concurrent state capture, helper protocol failures, repeated editor creation/close and popup ownership checked. The TLS stream harness authenticated a one-use ticket, decoded a nonblank frame, verified dimensions and sequence, dispatched synthetic pointer down/move/up and rejected input replay. The test VST generated stray mouse-leave and buttonless move messages. Both were filtered while dragging and mouse-leave reached the VST again after release. This harness exercises the stream directly, not the WPF approval UI.
- Hidden editor retest: 275 helper checks per vendor with Pro-Q 4 and Clarity Vx. The window was cloaked and not foreground before and after capture; decoded images inspected visually. Moving a normal window far outside the desktop had produced blank images and was discarded.
- Installed plugins: 269 helper checks per run including parameter discovery, vendor state capture/restore, editor identity and offline processing. Measured 737 parameters for FabFilter Pro-Q 4, 135 for the Waves WaveShell 17.1 Clarity Vx Stereo identifier, one for Elka Mini Spectrum. No automated changes to vendor controls or assertion that every vendor responds to posted input.
- The example file is an array of separate control messages, including alternative sessions and synthetic credentials. All 65 entries covering the 31 command types validated with PowerShell Test-Json against the supplied schema. Each wire JSON frame carries **one** object, not the array.

## Streaming samples

On this PC over loopback TLS. The harness includes the sender, receiver, first JPEG decoder and offline IPC probes. CPU is total process CPU time across cores during the measurement, **not** system utilization. Working set is the process total at the end, **not** additional RAM per stream. JPEG throughput excludes TCP/TLS framing. First image includes receipt and decoding from the video ACK, not approval, opening time or interactive latency. IPC is the mean round trip for 120 offline helper blocks before video vs another 120 just after the first image; it is not a VoiceMeeter callback measurement.

| Editor / requested FPS | Image | Frames / elapsed | JPEG bytes | First image | CPU ms | Working set MiB | Offline IPC ms before / during |
|---|---|---|---:|---:|---:|---:|---|
| Static probe / 30 | 260x120 | 1 / 4.00 s | 2717 | 98 ms | 312 | 97.6 | 0.053 / 0.045 |
| Elka Mini Spectrum / 30 | 430x160 | 6 / 2.11 s | 66456 | 91 ms | 156 | 99.5 | 0.063 / 0.044 |
| Pro-Q 4 / 30 | 1178x790 | 60 / 2.00 s | 3713848 | 109 ms | 672 | 112.2 | 0.061 / 0.040 |
| Clarity Vx / 30 | 442x255 | 60 / 2.00 s | 1173420 | 99 ms | 391 | 103.3 | 0.205 / 0.216 |
| Pro-Q 4 / 60 | 1178x790 | 320 / 6.00 s | 18649982 | 107 ms | 2297 | 110.4 | 0.056 / 0.046 |
| Static probe hidden / 30 | 260x120 | 1 / 4.00 s | 2690 | 86 ms | 125 | 97.5 | 0.054 / 0.038 |
| Pro-Q 4 hidden / 30 | 1178x790 | 61 / 2.01 s | 3774187 | 93 ms | 469 | 116.5 | 0.051 / 0.039 |
| Clarity Vx hidden / 30 | 442x255 | 60 / 2.00 s | 1171740 | 94 ms | 438 | 103.6 | 0.169 / 0.186 |

The 30 FPS Pro-Q and Waves samples used approximately 14.9 and 4.7 Mbit/s of JPEG data. Pro-Q at requested 60 FPS averaged 53.3 FPS and 24.9 Mbit/s in the instrumented run (51.7-54.5 FPS across three runs). Windows raw GPU engine counters for the harness PID over a 5.91 s interval: 527785 running ticks / 59066175 wall ticks, approximately 0.89% of its 3D engine. Not total GPU use or a baseline-subtracted delta. Static windows can stop producing images entirely. Separate worker working sets before opening and after closing the editor were 31.8/167.6 MiB for the first Pro-Q run and 451.4/550.5 MiB for Waves; those are plugin-process totals, not streaming overhead.

## H.264 comparison

Hidden editors, offline input, encrypted loopback. Add `--sample --parked --preview` to the vendor stream check, then repeat with `--h264`. Add `--60fps` for high-rate tests. Run ffprobe -count_frames on the resulting test-editor-30.h264 or test-editor-60.h264 before another run overwrites it. No external decoder ships with the host.

| Editor / requested FPS | Codec | Frames / seconds | Payload bytes | Mbps | Harness CPU ms | Working set MiB |
|---|---|---:|---:|---:|---:|---:|
| Pro-Q 4 / 30 | JPEG | 177 / 6.02 | 10495457 | 13.95 | 1188 | 115.3 |
| Pro-Q 4 / 60 | JPEG | 342 / 6.01 | 20246126 | 26.95 | 1422 | 114.7 |
| Pro-Q 4 / 30 | H.264 | 180 / 6.02 | 1016537 | 1.35 | 734 | 131.8 |
| Pro-Q 4 / 60 | H.264 | 348 / 6.00 | 1053686 | 1.40 | 953 | 132.6 |
| Clarity Vx / 30 | H.264 | 181 / 6.01 | 425045 | 0.57 | 531 | 129.1 |
| Clarity Vx / 60 | H.264 | 340 / 6.02 | 427006 | 0.57 | 688 | 128.2 |

The NVIDIA encoder delivered constrained baseline AVC with no B frames. An independent decoder read all 1049 vendor frames. Pro-Q used 1184x800 for 1178x790 client pixels; Waves used 448x256 for 442x255. Both 30 FPS images were checked visually. The static synthetic plugin produced one 1871-byte keyframe; its packet is in the handoff. Helper checks passed (275 per vendor run, 392 synthetic). The H.264 harness excludes decoding; the JPEG harness decodes its first image. Rates exclude framing, TLS and transport overhead. These are short samples of specific editor content, not fixed bandwidth or latency guarantees.

## Transport decision

- The [VB Matrix manual, p. 24](https://vb-audio.com/Matrix/VBMatrix_UserManual.pdf#page=24) describes application/display transmission with PNG or JPG up to 4K at 30 FPS. The [Banana manual, p. 50](https://vb-audio.com/Voicemeeter/VoicemeeterBanana_UserManual.pdf#page=50) discusses VBAN-Screen streams and VBAN-TEXT mouse movement/clicks. The [VBAN specification](https://vb-audio.com/Voicemeeter/VBANProtocol_Specifications.pdf) and [VBAN Screen product page](https://shop.vb-audio.com/en/win-apps/40-vbanscreen.html) did not establish a verified interoperable implementation for this host's arbitrary authorized plugin HWND, fragmentation/reassembly, packet loss recovery, authenticated control, cursor-free child targeting, Android receiver and redistribution rights as a complete solution. These questions remain unresolved, not claims that VBAN cannot do it. No invented packets, vendor SDK redistribution or VBAN-FRAME capability.
- [Windows Graphics Capture](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) targets only the editor through [CreateForWindow](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow). D3D11 crops to the client. One picture at a time goes over the authenticated TLS socket. TCP loss can still delay delivery.
- Negotiated [H.264](https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder) uses D3D11 NV12 conversion and an [asynchronous hardware transform](https://learn.microsoft.com/en-us/windows/win32/medfound/asynchronous-mfts). JPEG remains available when offered. The Android viewer must add AVC decoding before it can select H.264. Other GPU vendors, resizing on a live stream and sustained Wi-Fi loads remain unverified.

## Remaining acceptance checks

- On a private LAN verify unicast and directed broadcast with multiple adapters, firewall settings, changed DHCP address, real Android trust pinning and reconnect after both graceful exit and forced termination. Test packet loss, slow clients and simultaneous editors on separate devices.
- Verify Windows approval, local Stop sharing, devices revoked during a drag, resizing and physical pointer alignment at mixed DPI across monitors. Check game focus, GPU-specific vendor UIs and unsupported detached menus. Keyboard messages do not emulate a global keyboard state. A posted message is not proof that a vendor acted on it.
- Check local editor changes, vendor automation and program selection on actual VSTs, including multiple copies on different strips. Test the main app's in-process bridge as well as helpers. Large or misbehaving synchronous plugin control calls can delay WPF; the separate stream cannot fix a blocked plugin.
- Measure real phone tap-to-display latency (target <50 ms, unverified), sustained resource use and VoiceMeeter DSP overruns with editors off, idle, 30 and 60 FPS. Listen in both callback directions with the same chain before treating this as accepted. No Android app or live mixer was used for these measurements.
