# FX Host Remote API v1

Windows server: **Reworked only**, independent of VBAN, the existing local Skin Studio pipe and audio callbacks. Disabled by default. Settings > Remote API controls one selected IPv4 adapter, UDP/TCP ports (1024-65535), editor access, editor limit (1-8, default 1), pairing and revocation. Apply restarts the listener and closes sessions. Settings and a current-user DPAPI-protected TLS key are separate from song/settings exports in `%LOCALAPPDATA%\ElkaSoft\VoiceMeeterFxHost-Reworked\remote-v1.json`.

[Android workflow](FX_REMOTE_ANDROID_HANDOVER.md) | [Message schema](FX_REMOTE_API_V1.schema.json) | [Examples](FX_REMOTE_API_EXAMPLES.json) | [Verification](FX_REMOTE_API_TEST_REPORT.md)

The examples file is a collection, not a single session or a JSON array to send on the wire. Each element is a complete message. The reconnect exchange starts on a new control connection; the messages with requestId "video" belong to the separate streaming socket. All IDs, pins and credentials are synthetic. The schema describes canonical v1 messages. Validate client output against it; tolerate additional fields in future server responses.

## Wire and trust

- UDP 6990 by default: one UTF-8 JSON datagram, no prefix; max discovery request 1024 bytes. Send HOST_DISCOVER by unicast or local subnet broadcast. Receive HOST_INFO on the sending socket. These are application defaults, not assigned VBAN ports. TCP defaults to 6991. Only loopback (default), RFC1918 or IPv4 link-local adapters are selectable. A peer must have a local address on the same subnet. TCP binds to the selected IP. LAN UDP reception uses [Winsock IP_IFLIST](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ip-socket-options) on the broadcast-capable wildcard socket and checks packet interface index. Exclusive binds reject conflicts; no alternate ports, UPnP or firewall changes.
- Each TCP connection starts with [TLS](https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream) 1.2 or 1.3. Pin the full leaf certificate DER SHA-256 (uppercase hex, no colons) from the local settings UI. The host certificate is self-signed. Verify before sending credentials, including on the second TCP connection. An unverified discovery response is not a trust anchor. A changed pin requires user review.
- Inside TLS, each JSON frame is unsigned 32-bit big-endian byte length (1-1048576), then exactly that many UTF-8 bytes. No BOM, newline or terminator. The only exception is video after its own ACK. Read exactly; writes may be split or joined. Bad lengths, malformed envelopes or wrong versions can close TCP without a response. Invalid UDP requests are ignored.
- Envelope keys are case-sensitive: `protocol:"VMFX_REMOTE"`, `version:1`, `type` (1-48 characters), `requestId` (client string 1-80, no control characters; echoed in responses, null on pushes), `payload` (object; optional for discovery/info). Max JSON depth 20. Keep IDs unique for outstanding operations. All IDs described as UUIDs are canonical lowercase hyphenated strings. Ignore unknown response fields.
- Except HOST_DISCOVER and HOST_INFO, **every client payload includes sessionId**, even on an authenticated connection. Below, this common field is implicit. Server pushes do not need it unless stated. Never reuse instances across connections. Allow eight simultaneous TCP control connections, 32 paired devices, 20 discovery requests/s and 12 new TCP attempts/s per host, 160 messages/s per connection, combined 24 list/parameter-page/program-list reads/s, two program changes/s. Rate windows reset after one second. Slow peers can be disconnected if 32 outgoing control messages accumulate. Retry by resynchronizing.

## Discovery and lifecycle

| Client request | Additional payload | Result |
|---|---|---|
| HOST_DISCOVER (UDP) or HOST_INFO (TLS) | none | HOST_INFO, see below |
| HOST_AUTH (first pairing) | deviceName (1-64 printable characters), pairingCode (32 uppercase hex) | ACK with sessionId, deviceId UUID, token (64 uppercase hex), host (HOST_INFO payload) |
| HOST_AUTH (reconnect) | deviceId, token | same ACK with token null; keep previous token |
| HOST_HEARTBEAT | none | ACK with sessionId |
| HOST_SUBSCRIBE | none | ACK with revision; subscription lasts until disconnect |

HOST_INFO fields: persistent hostId UUID, per-process sessionId UUID, hostName, hostVersion, address, controlPort, mixerType (Standard/Banana/Potato/Unknown), mixerReady, tls=true, certificateSha256 and capabilities. Capabilities are booleans: fxChainList, pluginBypass, parameterControl, remoteEditor, presetManagement, chainReordering, pluginManagement. The last two are false. Presets mean plugin programs only. Editor support requires enablement and Windows capture support; capture/input may still fail for a particular plugin.

Generate the one-use code locally; expires after 120 seconds, dialog close or cancellation. Pair only on the intended PC. Revoke removes access and disconnects live clients. Complete TLS and control authentication within eight seconds. HOST_HEARTBEAT pushes {sessionId,revision,mixerReady} once a second after authentication. Send a client heartbeat every second too: four seconds without valid client traffic ends the session. HOST_SHUTDOWN {sessionId} is best effort on orderly stop. At three seconds without server heartbeats mark unavailable, disconnect and rediscover. After any connection loss reauthenticate, fetch capabilities, subscribe and list again. Session ID changes on restart, not listener reconfiguration. No replay of unacknowledged edits.

## Channels and revisions

FX_LIST with no channelId returns FX_LIST_RESULT {revision,channels:[{channelId,name,routingPosition,channels,count,related}]}. A channelId string selects FX_LIST_RESULT {revision,channelId,name,routingPosition,channels,plugins,related}. Here channels in a channel record is its pin count; related lists channel IDs linked by sidechains. Input strips use IN-IN, output buses OUT-OUT. No main callback endpoint is added. Use enumeration, not a fixed strip count.

| Edition | strip.hardware.N | strip.virtual.S | bus.hardware.aN | bus.virtual.bN |
|---|---|---|---|---|
| Standard | 1-2 | vaio | 1-2 | 1 |
| Banana | 1-3 | vaio, aux | 1-3 | 1-2 |
| Potato | 1-5 | vaio, aux, vaio3 | 1-5 | 1-3 |

A plugin has instanceId UUID, channelId, name (possibly alias), originalName, format, position (zero-based graph order), enabled, bypassed, failed, group (display name or null), sidechainInputs (pin count), sidechainIn and sidechainOut. Optional metadata fields are nullable: manufacturer, classId (JUCE description uniqueId in hex, **not** a VST3 FUID or an instance ID), hasEditor, hasParameters, latencySamples, presetName. Info is cached for up to a second. The list is a projection of reachable processors in both directions, flattening connected groups and not crossing sidechains. A shared processor has one ID, even on multiple channels. Disconnected canvas-only processors are not remotely controllable. Names, slot numbers and positions are never command targets.

One graph revision can create several subscription events. FX_CHAIN_CHANGED {channelId,revision}, FX_PLUGIN_REMOVED {channelId,revision,instanceId}, FX_PLUGIN_ADDED and FX_PLUGIN_STATE_CHANGED {channelId,revision,plugin} invalidate that channel. Event metadata can be null. Bulk/wiring-only changes can send just FX_CHAIN_CHANGED {revision,resync:true}. On resync or missed revision fetch fresh directory and details. Preset selection also sends FX_PLUGIN_STATE_CHANGED {instanceId,revision,program} without a graph revision increment.

## Control requests

Each request here includes instanceId. Work is dispatched to the existing host controls and JUCE message thread. No plugin file paths, state blobs or client-selected native handles.

| Request | Additional payload | Result |
|---|---|---|
| FX_BYPASS | bypassed (boolean) | ACK {instanceId,bypassed,revision}; existing power link applies |
| FX_GET_PARAMETERS | offset? (default 0), watch? (default subscribed) | FX_PARAMETERS_RESULT {instanceId,offset,count,parameters} |
| FX_BEGIN_EDIT / FX_END_EDIT | parameterId | ACK {instanceId,parameterId} |
| FX_SET_PARAMETER | parameterId, normalized | ACK {instanceId,parameterId,normalized}, actual value |
| FX_GET_PRESETS | offset? (default 0) | FX_PRESETS_RESULT {instanceId,offset,programs} |
| FX_SET_PRESET | program | ACK {instanceId,offset:program,programs} |

Offsets, program indices and parameterId are zero-based integers 0-1000000. Pages have up to 64 items; count is the total. programs is {count,current,names:[string]} with names starting at offset. current can be -1. No external preset files. Parameters carry parameterId (JUCE index for this live instance), name, unit, normalized and defaultNormalized (0..1), display, stepCount (0 continuous/unknown), automatable and readOnly (non-automatable parameters are not remotely writable). A single set wraps its own gesture. For continuous controls begin, set repeatedly, end. Other clients cannot change a parameter during an active gesture; programs cannot change during an edit. At most 32 concurrent gestures. Disconnect ends owned gestures.

Use HOST_SUBSCRIBE before watch=true. Up to 16 distinct pages are watched in total. Unwatch with watch=false at the same offset. The host samples watched values every 250 ms. FX_PARAMETER_CHANGED pushes are {instanceId,parameterId,normalized} or {instanceId,changes:[{parameterId,normalized}]}; {instanceId,offset,resync:true} means re-fetch and re-watch that page. A remote set goes straight to other interested peers; the origin receives its ACK. Do not echo value updates back to the server.

During an explicit edit gesture the host can combine adjacent queued FX_SET_PARAMETER requests for the same instance and parameter into the latest value. Each request receives the resulting value or error. Poll updates for that parameter are suppressed for the editing peer during its gesture. Standalone writes and begin/end events stay separate. Match replies by requestId: a heartbeat can be answered before a pending edit.

## Original editor stream

1. FX_OPEN_EDITOR {instanceId,supportedTransports:["H264_TLS","JPEG_TLS"],preferredFps?:30}. Offer 1-16 transport strings including at least one supported codec. The host prefers H264_TLS if offered and a hardware encoder starts, otherwise JPEG_TLS if offered. Existing JPEG-only clients stay on JPEG. Requested FPS is 1-60 (default 30). One pending/open editor per device and one owner per instance; invitations count against the configured limit. Requests are spaced at least 500 ms apart per connection (five seconds with approval enabled). The owner must keep the control socket open.
2. With Remote graphical editors enabled, authenticated paired devices (including existing pairings) proceed directly to READY by default. Only when the PC user enables **Ask before opening editors** for this device does the server first send ACK {instanceId,pendingApproval:true}, as illustrated in the examples. This ACK does **not** authorize input. The Windows user then has 30 s to approve; declining or timing out yields FX_EDITOR_ERROR. The tray menu can stop ongoing sharing. Revoke the device to prevent future access.
3. FX_EDITOR_READY uses the same requestId: {editorSessionId,instanceId,width,height,transport,fps,streamPort,streamToken}. The selected transport is fixed for the session. From the same client IP connect to that host and port within 10 s including TLS and authentication. Verify the same certificate pin, then send one framed HOST_AUTH {sessionId,editorSessionId,streamToken} on this socket. The ticket is 64 uppercase hex characters and the listener accepts only one connection. A framed ACK {editorSessionId} precedes binary video. Failure may simply close this socket; inspect control events. Never transmit input, heartbeats or JSON on the video socket after the ACK.
4. Each binary frame has a **16-byte header**, four unsigned big-endian 32-bit integers in order: byte length (1-16777216, header excluded), frame sequence (starts at 1), width, height. Read exactly that many bytes. Header dimensions are physical client-area pixels, max 4096 each, max 8847360 pixels. No audio or timestamps. FX_EDITOR_RESIZED {editorSessionId,width,height} on control reports first frame and size changes. The sender polls for new frames at the requested rate, dropping to 5 Hz after 1.5 s without a new image or input. Input wakes idle polling. There is no continuous resend of a static frame. No first frame after three seconds or a video write taking over two seconds ends the stream.
   - JPEG_TLS: one independent JPEG (quality 82) with exactly the header dimensions.
   - H264_TLS: one Annex B H.264 access unit per frame, no container. The first unit and first after every client size change include SPS, PPS and an IDR. The hardware input is NV12, scaled to the next multiple of 16 per dimension (not padded). Fit the full decoded picture to the header dimensions for display and input mapping. For example 442x255 uses 448x256. Feed interdependent units in order; do not drop compressed P frames. Sequence numbers continue across a resize. On a decoder failure close and offer a fresh JPEG-only session, never switch codecs in place.
5. Send FX_EDITOR_INPUT on **control** {editorSessionId,sequence,action,...}. sequence is a strictly increasing integer 1-2147483647 per editor; advance even after errors. ACK {editorSessionId,sequence} confirms host handling, not plugin acceptance. Adjacent queued pointerMove requests for the same editor can share one posted move at the newest position, with a reply for every sequence. Presses, releases, wheel and key events stay separate and ordered. Every pointer action requires x,y normalized 0..1 from top-left of current client area. Actions:
   - pointerMove; pointerDown, pointerUp, click or doubleClick with button "left" or "right" (button not needed for pointerMove). Drag = down, moves, matching up.
   - wheel with delta integer -1200..1200.
   - keyDown or keyUp with key: Shift, Control, Enter, Escape, Backspace, Space, Left, Right, Up, Down, Delete, A-Z or 0-9. Select an editor child first. No arbitrary text, global shortcuts or system keys. Release held keys before changing child.
6. FX_CLOSE_EDITOR {editorSessionId} results in FX_EDITOR_CLOSED {editorSessionId} with the requestId. A local close, loss of capture or disconnect also tears down the stream and releases tracked input; unsolicited events use a null ID. An editor opened for this request is closed when still identifiable. One already open locally remains open. Reopen explicitly; tickets are never resumed.

With **Hide remote editors on PC** enabled (default), FX Host [cloaks](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute) newly created editors before showing them. The real VST still draws on the PC. Opening that editor locally ends the hidden session. A pre-existing visible editor is reused and left open on disconnect. No duplicate processing instance is created. For incompatible plugins turn off hiding on the PC and explicitly reopen the viewer.

The server verifies the authorized JUCE editor property, HWND and PID and only posts messages to it or its same-process children. Mouse coordinates use the current client rectangle and child mapping. Where the editor owns the target thread, a temporary drag guard filters stray mouse-leave and buttonless move messages. Plugins that read physical cursor state may still ignore or misinterpret background input. Minimized windows and separate vendor dialogs are not streamed. There is no global cursor, keyboard, desktop capture or focus-forcing fallback.

## Errors

ERROR {code,message} is a request failure. FX_EDITOR_ERROR {code,message,instanceId} during approval or {code,message,editorSessionId} after READY can be followed by CLOSED. Text is for display; branch on code.

| Codes | Action |
|---|---|
| STALE_SESSION, UNAUTHORIZED | Disconnect, rediscover and verify credentials. Do not retry an old ticket. |
| INVALID_REQUEST, UNKNOWN_COMMAND, TOO_LARGE, UNKNOWN_CHANNEL | Correct the payload or fetch the directory again. |
| RATE_LIMIT, BUSY, LIMIT | Back off, release pages/gestures or wait for loading to finish. |
| UNAVAILABLE, PLUGIN_ERROR, STALE_INSTANCE | Refresh capabilities/list. Check failed/missing plugin or unsupported native operation. |
| NOT_SUBSCRIBED, NO_EDIT | Subscribe first, or correct gesture state. |
| EDITORS_DISABLED, UNSUPPORTED_TRANSPORT, DECLINED, APPROVAL_TIMEOUT, EDITOR_UNAVAILABLE | Check Windows setup/consent; use parameters instead. |
| EDITOR_CLOSED, STALE_EDITOR, NOT_STREAMING, STALE_INPUT, INPUT_UNAVAILABLE | Stop input. Check ownership, active video, sequencing and supported controls. |
| CAPTURE_UNAVAILABLE, CAPTURE_LOST, NO_FRAMES, SIZE_LIMIT, STREAM_FAILED | Close the viewer. Check editor size, GPU/capture support or video connection. |
| ENCODER_FAILED | The H.264 encoder could not deliver a valid stream. Offer a new JPEG_TLS session. |

A malformed envelope, stream failure, authentication timeout, exhausted rate budget or transport loss may terminate the connection. Do not interpret a missing ACK as an undo.
