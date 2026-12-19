#pragma once

#include <juce_audio_processors/juce_audio_processors.h>
#include <algorithm>
#include <functional>
#include <stdexcept>
#include <utility>

#if JUCE_WINDOWS
#include <windows.h>
#ifdef ELKA_REWORKED_REMOTE
#include <commctrl.h>
#include <dwmapi.h>
#endif
#endif

namespace elka
{
class PluginEditorWindow final : public juce::DocumentWindow
{
public:
    PluginEditorWindow(juce::AudioPluginInstance& plugin, const juce::String& title,
                       std::function<void()> closeEditor, juce::File savedPlacement = {}, bool offscreen = false)
        : juce::DocumentWindow(
              title,
              juce::Colours::black,
              juce::DocumentWindow::closeButton | juce::DocumentWindow::minimiseButton,
              !offscreen),
          onClose(std::move(closeEditor)), placementFile(std::move(savedPlacement))
    {
        auto* editor = plugin.createEditorAndMakeActive();
        if (editor == nullptr)
            throw std::runtime_error("The loaded plugin did not provide an editor window.");

        setUsingNativeTitleBar(true);
        setResizable(true, false);
       #ifdef ELKA_REWORKED_REMOTE
        if (offscreen)
        {
            parked = true;
            juce::TopLevelWindow::addToDesktop();
        }
       #endif
        setContentOwned(editor, true);

        const int width = std::max(420, editor->getWidth());
        const int height = std::max(280, editor->getHeight());
        centreWithSize(width, height);
       #ifdef ELKA_REWORKED_REMOTE
        if (offscreen)
        {
            const auto hwnd = static_cast<HWND>(getWindowHandle());
            normalStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (normalStyle & ~WS_EX_APPWINDOW) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            // An off-monitor or minimized editor can stop rendering. Keep the
            // surface composed but invisible, before the first JUCE show.
            const BOOL cloak = TRUE;
            if (FAILED(DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, &cloak, sizeof(cloak))) ||
                !SetPropW(hwnd, RemoteProperty, reinterpret_cast<HANDLE>(1)))
                throw std::runtime_error("Cannot hide the remote editor.");
        }
       #endif
        if (!offscreen && placementFile.existsAsFile())
            restoreWindowStateFromString(placementFile.loadFileAsString());
        setVisible(true);
       #if JUCE_WINDOWS
        SetPropW(static_cast<HWND>(getWindowHandle()), EditorProperty, reinterpret_cast<HANDLE>(&plugin));
       #endif
        if (!offscreen) bringToFront();
    }

    ~PluginEditorWindow() override
    {
        // UI state only. Audio callbacks never access this file or editor bounds.
       #ifdef ELKA_REWORKED_REMOTE
        if (parked)
        {
            RemovePropW(static_cast<HWND>(getWindowHandle()), RemoteProperty);
            placementFile = juce::File();
        }
       #endif
        if (placementFile != juce::File())
        {
            const auto state = getWindowStateAsString();
            if (state.isNotEmpty() && placementFile.getParentDirectory().createDirectory().wasOk())
                placementFile.replaceWithText(state);
        }
       #if JUCE_WINDOWS
        if (auto hwnd = static_cast<HWND>(getWindowHandle())) RemovePropW(hwnd, EditorProperty);
       #endif
        // Destroy the plugin view while its full host window (including resize
        // controls and virtual callbacks) still exists, not in a base destructor.
        clearContentComponent();
    }

    static juce::File placementFileFor(const juce::AudioPluginInstance& plugin, const juce::String& title)
    {
        const auto local = juce::SystemStats::getEnvironmentVariable("LOCALAPPDATA", {});
        if (local.isEmpty()) return {};
        const auto identity = plugin.getPluginDescription().createIdentifierString() + "|" + title;
        return juce::File(local).getChildFile("ElkaSoft/VoiceMeeterFxHost/EditorWindows")
            .getChildFile(juce::String::toHexString(identity.hashCode64()) + ".bounds");
    }

   #if JUCE_WINDOWS
    // Window-only query: no audio IPC or message-thread wait, including sandboxed editors.
    static bool isOpenForProcess(DWORD process, const void* plugin = nullptr)
    {
        if (process == 0) return false;
        struct Search { DWORD process; const void* plugin; bool found; } search { process, plugin, false };
        EnumWindows([](HWND window, LPARAM data) -> BOOL
        {
            auto& search = *reinterpret_cast<Search*>(data);
            DWORD owner = 0;
            GetWindowThreadProcessId(window, &owner);
            if (owner != search.process || !IsWindowVisible(window)) return TRUE;
            const auto identity = GetPropW(window, EditorProperty);
            if (identity && (!search.plugin || identity == search.plugin))
            {
                search.found = true;
                return FALSE;
            }
            return TRUE;
        }, reinterpret_cast<LPARAM>(&search));
        return search.found;
    }
   #endif

    void closeButtonPressed() override
    {
        setVisible(false);
        // Release the editor after the native close event unwinds. A removed or
        // replaced window must not run a pending close against its former owner.
        juce::Component::SafePointer<PluginEditorWindow> window(this);
        juce::MessageManager::callAsync([window]
        {
            if (window != nullptr)
            {
                auto closeEditor = window->onClose;
                closeEditor();
            }
        });
    }

    void bringToFront()
    {
       #ifdef ELKA_REWORKED_REMOTE
        if (parked)
        {
            auto hwnd = static_cast<HWND>(getWindowHandle());
            RemovePropW(hwnd, RemoteProperty);
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, normalStyle);
            parked = false;
            centreWithSize(getWidth(), getHeight());
            if (placementFile.existsAsFile())
                restoreWindowStateFromString(placementFile.loadFileAsString());
            const BOOL cloak = FALSE;
            DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, &cloak, sizeof(cloak));
        }
       #endif
        toFront(true);
       #if JUCE_WINDOWS
        if (auto* hwnd = static_cast<HWND>(getWindowHandle()))
        {
            ShowWindow(hwnd, SW_SHOWNORMAL);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
       #endif
    }

#ifdef ELKA_REWORKED_REMOTE
    bool isParked() const noexcept { return parked; }

    bool guardRemoteDrag(HWND target)
    {
        auto root = static_cast<HWND>(getWindowHandle());
        if (target != root && !IsChild(root, target)) return false;
        // Only subclass the addressed child on our own editor thread. A vendor
        // with a separate UI thread retains the normal targeted input path.
        if (GetWindowThreadProcessId(target, nullptr) != GetCurrentThreadId()) return false;
        if (!SetWindowSubclass(target, dragMessages, DragId, GetTickCount64())) return false;
        // Let the sender distinguish "posted" from "the editor took the move".
        // A missing receipt simply disables pacing for this particular window.
        SetPropW(target, DragReceipt, reinterpret_cast<HANDLE>(1));
        return true;
    }
#endif
private:
#ifdef ELKA_REWORKED_REMOTE
    inline static constexpr auto RemoteProperty = L"ElkaFxHost.ParkedEditor";
    inline static constexpr auto DragReceipt = L"ElkaFxHost.DragReceipt";
    inline static constexpr UINT_PTR DragId = 0x454C4B41;
    bool parked = false;
    LONG_PTR normalStyle = 0;

    void visibilityChanged() override
    {
        // TopLevelWindow normally activates the window on its first show.
        if (!parked) juce::DocumentWindow::visibilityChanged();
    }

    static LRESULT CALLBACK dragMessages(HWND target, UINT message, WPARAM keys, LPARAM position,
                                         UINT_PTR id, DWORD_PTR lastMove)
    {
        // JUCE otherwise samples the physical cursor on a synthetic mouse leave.
        // Remove the guard before delivering up/cancel, including disconnects.
        if (message == WM_LBUTTONUP || message == WM_RBUTTONUP || message == WM_CANCELMODE ||
            message == WM_CAPTURECHANGED || message == WM_NCDESTROY || GetTickCount64() - lastMove > 10000)
        {
            RemovePropW(target, DragReceipt);
            RemoveWindowSubclass(target, dragMessages, id);
        }
        else if (message == WM_MOUSELEAVE || message == WM_NCMOUSELEAVE)
            return 0;
        else if (message == WM_MOUSEMOVE)
        {
            if (!(keys & (MK_LBUTTON | MK_RBUTTON))) return 0;
            SetWindowSubclass(target, dragMessages, id, GetTickCount64());
            if (auto count = reinterpret_cast<UINT_PTR>(GetPropW(target, DragReceipt)))
                SetPropW(target, DragReceipt, reinterpret_cast<HANDLE>(count + 1));
        }
        return DefSubclassProc(target, message, keys, position);
    }
#endif
   #if JUCE_WINDOWS
    inline static constexpr auto EditorProperty = L"ElkaFxHost.PluginEditor";
   #endif
    std::function<void()> onClose;
    juce::File placementFile;
};
}
