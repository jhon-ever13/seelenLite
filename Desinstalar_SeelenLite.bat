@echo off
setlocal
echo ============================================
echo   Desinstalando SeelenLite...
echo ============================================
echo.

taskkill /F /IM SeelenLite.exe >nul 2>&1
timeout /t 1 /nobreak >nul

echo [1/3] Restaurando barra de tareas de Windows...
powershell -NoProfile -Command "Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public class TB { [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; } [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public int lParam; } [DllImport(\"user32.dll\")] public static extern IntPtr FindWindow(string c, string n); [DllImport(\"user32.dll\")] public static extern bool ShowWindow(IntPtr h, int cmd); [DllImport(\"user32.dll\")] public static extern bool EnableWindow(IntPtr h, bool e); [DllImport(\"user32.dll\")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint k, byte a, uint f); [DllImport(\"shell32.dll\")] public static extern uint SHAppBarMessage(uint msg, ref APPBARDATA d); }'; $h = [TB]::FindWindow('Shell_TrayWnd', $null); if ($h -ne [IntPtr]::Zero) { $d = New-Object TB+APPBARDATA; $d.cbSize = [System.Runtime.InteropServices.Marshal]::SizeOf($d); $d.hWnd = $h; $d.lParam = 0; [TB]::SHAppBarMessage(0x0A, [ref]$d) | Out-Null; [TB]::SetLayeredWindowAttributes($h, 0, 255, 2) | Out-Null; [TB]::EnableWindow($h, $true) | Out-Null; [TB]::ShowWindow($h, 5) | Out-Null }"

echo [2/3] Quitando inicio automatico y acceso directo...
reg delete "HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" /v "SeelenLite" /f >nul 2>&1
del /F /Q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\SeelenLite.lnk" >nul 2>&1

echo [3/3] Eliminando archivos instalados...
rmdir /S /Q "%LOCALAPPDATA%\SeelenLite" >nul 2>&1

echo.
echo SeelenLite fue desinstalado y tu barra de Windows fue restaurada.
pause
