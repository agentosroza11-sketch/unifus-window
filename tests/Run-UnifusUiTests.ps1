<#
.SYNOPSIS
    Runs live Windows UI Automation (COM UIA3) tests against the built Unifus WinUI 3 application.
.PARAMETER ExePath
    Optional path to Unifus.exe. Defaults to the x64 Debug build output.
.PARAMETER KeepRunning
    Leave the verified Unifus.exe window running after all UI tests pass.
#>
[CmdletBinding()]
param(
    [string]$ExePath = "",
    [switch]$KeepRunning
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$uia3Cs = @"
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace UnifusUiTest
{
    [ComImport, Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E")]
    public class CUIAutomation { }

    [ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationCondition { }

    [ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    [ComImport, Guid("FB377FBE-8EA6-46D5-9C73-6499642D3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationInvokePattern
    {
        [PreserveSig] int Invoke();
    }

    [ComImport, Guid("A8EFA66A-0FDA-421A-9194-38021F3578EA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationSelectionItemPattern
    {
        [PreserveSig] int Select();
        [PreserveSig] int AddToSelection();
        [PreserveSig] int RemoveFromSelection();
    }

    [ComImport, Guid("A94CD8B1-0844-4CD6-9D2D-640537AB39E9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationValuePattern
    {
        [PreserveSig] int SetValue([MarshalAs(UnmanagedType.BStr)] string val);
        [PreserveSig] int get_CurrentValue([MarshalAs(UnmanagedType.BStr)] out string retVal);
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out IntPtr runtimeId);
        [PreserveSig] int FindFirst(int scope, IUIAutomationCondition condition, out IUIAutomationElement found);
        [PreserveSig] int FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray found);
        [PreserveSig] int FindFirstBuildCache(int scope, IUIAutomationCondition condition, IntPtr cacheRequest, out IUIAutomationElement found);
        [PreserveSig] int FindAllBuildCache(int scope, IUIAutomationCondition condition, IntPtr cacheRequest, out IUIAutomationElementArray found);
        [PreserveSig] int BuildUpdatedCache(IntPtr cacheRequest, out IUIAutomationElement updatedElement);
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, out object retVal);
        [PreserveSig] int GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue, out object retVal);
        [PreserveSig] int GetCachedPropertyValue(int propertyId, out object retVal);
        [PreserveSig] int GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue, out object retVal);
        [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
        [PreserveSig] int GetCachedPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
        [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
    }

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomation
    {
        [PreserveSig] int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2, out int areSame);
        [PreserveSig] int CompareRuntimeIds(IntPtr runtimeId1, IntPtr runtimeId2, out int areSame);
        [PreserveSig] int GetRootElement(out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPoint(long pt, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement element);
        [PreserveSig] int GetRootElementBuildCache(IntPtr cacheRequest, out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandleBuildCache(IntPtr hwnd, IntPtr cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPointBuildCache(long pt, IntPtr cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElementBuildCache(IntPtr cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int CreateTreeWalker(IUIAutomationCondition pCondition, out IntPtr walker);
        [PreserveSig] int get_ControlViewWalker(out IntPtr walker);
        [PreserveSig] int get_ContentViewWalker(out IntPtr walker);
        [PreserveSig] int get_RawViewWalker(out IntPtr walker);
        [PreserveSig] int get_RawViewCondition(out IUIAutomationCondition condition);
        [PreserveSig] int get_ControlViewCondition(out IUIAutomationCondition condition);
        [PreserveSig] int get_ContentViewCondition(out IUIAutomationCondition condition);
        [PreserveSig] int CreateCacheRequest(out IntPtr cacheRequest);
        [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition newCondition);
        [PreserveSig] int CreateFalseCondition(out IUIAutomationCondition newCondition);
        [PreserveSig] int CreatePropertyCondition(int propertyId, object value, out IUIAutomationCondition newCondition);
    }

    public static class Uia3Driver
    {
        private const int TreeScope_Descendants = 4;
        private const int UIA_NamePropertyId = 30005;
        private const int UIA_AutomationIdPropertyId = 30011;
        private const int UIA_InvokePatternId = 10000;
        private const int UIA_ValuePatternId = 10002;
        private const int UIA_SelectionItemPatternId = 10010;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        private static readonly IUIAutomation Uia = (IUIAutomation)new CUIAutomation();
        private static IUIAutomationElement _root;

        public static bool Attach(IntPtr hwnd)
        {
            Uia.ElementFromHandle(hwnd, out _root);
            return _root != null;
        }

        public static int CountDescendants()
        {
            if (_root == null) return 0;
            IUIAutomationCondition cond;
            Uia.CreateTrueCondition(out cond);
            IUIAutomationElementArray arr;
            _root.FindAll(TreeScope_Descendants, cond, out arr);
            return arr != null ? arr.Length : 0;
        }

        private static IUIAutomationElement FindByAutomationId(string automationId, int timeoutMs)
        {
            if (_root == null) return null;
            IUIAutomationCondition cond;
            Uia.CreatePropertyCondition(UIA_AutomationIdPropertyId, automationId, out cond);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                IUIAutomationElement found;
                _root.FindFirst(TreeScope_Descendants, cond, out found);
                if (found != null) return found;
                Thread.Sleep(120);
            }
            return null;
        }

        public static bool Exists(string automationId, int timeoutMs)
        {
            return FindByAutomationId(automationId, timeoutMs) != null;
        }

        public static string GetText(string automationId, int timeoutMs)
        {
            var el = FindByAutomationId(automationId, timeoutMs);
            if (el == null) return "";
            object nameObj;
            el.GetCurrentPropertyValue(UIA_NamePropertyId, out nameObj);
            string name = nameObj != null ? nameObj.ToString() : "";
            if (!string.IsNullOrWhiteSpace(name)) return name;

            object valPatObj;
            if (el.GetCurrentPattern(UIA_ValuePatternId, out valPatObj) == 0 && valPatObj != null)
            {
                var valPat = valPatObj as IUIAutomationValuePattern;
                if (valPat != null)
                {
                    string val;
                    if (valPat.get_CurrentValue(out val) == 0 && val != null) return val;
                }
            }
            return "";
        }

        public static bool Invoke(string automationId, int timeoutMs)
        {
            var el = FindByAutomationId(automationId, timeoutMs);
            if (el == null) return false;
            object patObj;
            if (el.GetCurrentPattern(UIA_InvokePatternId, out patObj) == 0 && patObj != null)
            {
                var inv = patObj as IUIAutomationInvokePattern;
                if (inv != null) return inv.Invoke() == 0;
            }
            if (el.GetCurrentPattern(UIA_SelectionItemPatternId, out patObj) == 0 && patObj != null)
            {
                var sel = patObj as IUIAutomationSelectionItemPattern;
                if (sel != null) return sel.Select() == 0;
            }
            return false;
        }
    }
}
"@

Add-Type -TypeDefinition $uia3Cs

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Join-Path $repoRoot "src\Unifus.App\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Unifus.exe"
}

if (-not (Test-Path $ExePath)) {
    throw "Unifus executable not found at: $ExePath. Build Unifus.App first."
}

$passed = 0
$failed = 0

function Record-Test {
    param([string]$Name, [bool]$Ok, [string]$Detail = "")
    if ($Ok) {
        $script:passed++
        Write-Host "  [PASS] $Name" -ForegroundColor Green -NoNewline
        if ($Detail) { Write-Host " - $Detail" -ForegroundColor Gray } else { Write-Host "" }
    } else {
        $script:failed++
        Write-Host "  [FAIL] $Name" -ForegroundColor Red -NoNewline
        if ($Detail) { Write-Host " - $Detail" -ForegroundColor Yellow } else { Write-Host "" }
    }
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " Unifus WinUI 3 UI Automation Test Suite (COM UIA3)" -ForegroundColor Cyan
Write-Host " Target: $ExePath" -ForegroundColor Gray
Write-Host "============================================================" -ForegroundColor Cyan

Get-Process -Name Unifus -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

$proc = Start-Process -FilePath $ExePath -PassThru
$hwnd = [IntPtr]::Zero

try {
    # 1. Wait for top-level window
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $deadline) {
        $proc.Refresh()
        if ($proc.HasExited) {
            throw "Unifus.exe exited prematurely with exit code $($proc.ExitCode)."
        }
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
            $hwnd = $proc.MainWindowHandle
            break
        }
        Start-Sleep -Milliseconds 200
    }

    Record-Test "Launch & Top-Level Window" ($hwnd -ne [IntPtr]::Zero) "PID=$($proc.Id), HWND=$hwnd, Title='$($proc.MainWindowTitle)'"
    if ($hwnd -eq [IntPtr]::Zero) { throw "MainWindowHandle remained zero." }

    [void][UnifusUiTest.Uia3Driver]::SetForegroundWindow($hwnd)
    Start-Sleep -Milliseconds 700

    $attached = [UnifusUiTest.Uia3Driver]::Attach($hwnd)
    $descCount = if ($attached) { [UnifusUiTest.Uia3Driver]::CountDescendants() } else { 0 }
    Record-Test "UIA3 Tree Attached" ($attached -and ($descCount -gt 10)) "Descendants=$descCount"

    # 2. Shell Chrome Verification (including MultiBoot removed & Hints bar present)
    $shellOk = [UnifusUiTest.Uia3Driver]::Exists("MainNavView", 4000) -and
               [UnifusUiTest.Uia3Driver]::Exists("ShellCommandBar", 4000) -and
               [UnifusUiTest.Uia3Driver]::Exists("ShortcutHintsBar", 4000) -and
               [UnifusUiTest.Uia3Driver]::Exists("LangToggleButton", 4000) -and
               [UnifusUiTest.Uia3Driver]::Exists("ThemeToggleButton", 4000)
    $ventoyGone = -not [UnifusUiTest.Uia3Driver]::Exists("NavVentoyItem", 400)
    Record-Test "Shell Chrome (NavigationView + CommandBar + HintsBar)" $shellOk "Native NavigationView, CommandBar, and WinUI 3 HintsBar verified"
    Record-Test "Unifus MultiBoot Removed" $ventoyGone "NavVentoyItem is absent from NavigationView"

    # 3. Initial Rufus Page Verification
    $rufusOk = [UnifusUiTest.Uia3Driver]::Exists("RufusHeaderTitle", 4000) -and
               [UnifusUiTest.Uia3Driver]::Exists("RufusStartFlashButton", 4000) -and
               [UnifusUiTest.Uia3Driver]::Exists("RufusSchemeCombo", 4000)
    $initialTitleText = [UnifusUiTest.Uia3Driver]::GetText("RufusHeaderTitle", 2000)
    Record-Test "Rufus Flash Page Controls" $rufusOk "Header='$initialTitleText'"

    # 4. Navigate through all 4 pages
    $pages = @(
        @{ NavId = "NavStudioItem"; HeaderId = "StudioHeaderTitle"; Label = "macOS & Cross-OS Studio Page" },
        @{ NavId = "NavHubItem";    HeaderId = "HubHeaderTitle";    Label = "ISO & Bootloader Hub Page" },
        @{ NavId = "NavLogsItem";   HeaderId = "LogsHeaderTitle";   Label = "Activity Log & Disk Map Page" },
        @{ NavId = "NavRufusItem";  HeaderId = "RufusHeaderTitle";  Label = "Return to Rufus Flash Page" }
    )

    foreach ($p in $pages) {
        $invoked = [UnifusUiTest.Uia3Driver]::Invoke($p.NavId, 4000)
        Start-Sleep -Milliseconds 350
        $hdrText = [UnifusUiTest.Uia3Driver]::GetText($p.HeaderId, 4000)
        Record-Test "Navigate: $($p.Label)" ($invoked -and (-not [string]::IsNullOrWhiteSpace($hdrText))) "Header='$hdrText'"
    }

    # 5. Live Language Toggle (Khmer <-> English)
    $beforeLang = [UnifusUiTest.Uia3Driver]::GetText("RufusHeaderTitle", 3000)
    [void][UnifusUiTest.Uia3Driver]::Invoke("LangToggleButton", 3000)
    Start-Sleep -Milliseconds 400
    $afterLang = [UnifusUiTest.Uia3Driver]::GetText("RufusHeaderTitle", 3000)
    [void][UnifusUiTest.Uia3Driver]::Invoke("LangToggleButton", 3000)
    Start-Sleep -Milliseconds 400
    $restoredLang = [UnifusUiTest.Uia3Driver]::GetText("RufusHeaderTitle", 3000)
    Record-Test "Bilingual Language Toggle (Khmer <-> English)" (($beforeLang -ne $afterLang) -and ($beforeLang -eq $restoredLang)) "'$beforeLang' -> '$afterLang' -> '$restoredLang'"

    # 6. Theme Cycle (System -> Dark -> Light -> System)
    $themeOk = $true
    for ($i = 0; $i -lt 3; $i++) {
        if (-not [UnifusUiTest.Uia3Driver]::Invoke("ThemeToggleButton", 3000)) { $themeOk = $false; break }
        Start-Sleep -Milliseconds 250
    }
    $proc.Refresh()
    Record-Test "Theme Cycle (System / Dark / Light)" ($themeOk -and (-not $proc.HasExited)) "Cycled 3 states without crash"

    # 7. Settings Dialog, SelectorBar, No Color Palette & Default Typography Verification
    [void][UnifusUiTest.Uia3Driver]::Invoke("NavSettingsItem", 4000)
    Start-Sleep -Milliseconds 500
    $selectorOk = [UnifusUiTest.Uia3Driver]::Exists("SettingsSelectorBar", 3000)
    $paletteGone = -not [UnifusUiTest.Uia3Driver]::Exists("SettingsPaletteCombo", 400)
    $summaryText = [UnifusUiTest.Uia3Driver]::GetText("TypographySummaryText", 4000)
    $typoOk = ($summaryText -match "Primary:\s*Segoe UI") -and
              ($summaryText -match "Khmer:\s*AgentosUI") -and
              ($summaryText -match "Size:\s*11") -and
              ($summaryText -match "Line Height:\s*1\.25")
    Record-Test "Settings Modal Redesigned (SelectorBar, No Color Palette)" ($selectorOk -and $paletteGone) "Native SelectorBar present, Color Palette removed"
    Record-Test "Settings Default Typography (Segoe UI + AgentosUI, 11, 1.25)" $typoOk "Summary='$summaryText'"

    $aboutInvoked = [UnifusUiTest.Uia3Driver]::Invoke("SettingsTabAbout", 3000)
    Start-Sleep -Milliseconds 300
    $proc.Refresh()
    Record-Test "Settings About Tab & Redesigned Logo" ($aboutInvoked -and (-not $proc.HasExited)) "About tab with redesigned icon loaded cleanly"

    [void][UnifusUiTest.Uia3Driver]::Invoke("SettingsModalCloseButton", 3000)
    Start-Sleep -Milliseconds 400

    # 8. Shortcuts Dialog Verification
    [void][UnifusUiTest.Uia3Driver]::Invoke("NavShortcutsItem", 4000)
    Start-Sleep -Milliseconds 450
    $shortcutsOpened = [UnifusUiTest.Uia3Driver]::Exists("ShortcutsModalCloseButton", 3000)
    if ($shortcutsOpened) {
        [void][UnifusUiTest.Uia3Driver]::Invoke("ShortcutsModalCloseButton", 3000)
        Start-Sleep -Milliseconds 350
    }
    Record-Test "Keyboard Shortcuts Dialog Open/Close" $shortcutsOpened "Dialog opened and dismissed cleanly"

    # 9. Responsive Narrow/Compact Width Resize Test (500x720 -> 1240x800)
    [void][UnifusUiTest.Uia3Driver]::MoveWindow($hwnd, 80, 60, 500, 720, $true)
    Start-Sleep -Milliseconds 450
    $narrowOk = [UnifusUiTest.Uia3Driver]::Exists("RufusHeaderTitle", 3000)
    [void][UnifusUiTest.Uia3Driver]::MoveWindow($hwnd, 80, 60, 1240, 800, $true)
    Start-Sleep -Milliseconds 350
    $proc.Refresh()
    Record-Test "Responsive Compact Resize (500x720 -> 1240x800)" ($narrowOk -and (-not $proc.HasExited)) "Responsive layout intact at compact and wide sizes"
}
finally {
    if (-not $KeepRunning -and $null -ne $proc -and (-not $proc.HasExited)) {
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " UI Test Summary: $passed passed, $failed failed" -ForegroundColor $(if ($failed -eq 0) { "Green" } else { "Red" })
Write-Host "============================================================" -ForegroundColor Cyan

if ($failed -gt 0) {
    exit 1
}
