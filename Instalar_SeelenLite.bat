@echo off
setlocal
echo ============================================
echo   Instalando SeelenLite en Windows...
echo ============================================
echo.

set "INSTALL_DIR=%LOCALAPPDATA%\SeelenLite"
set "EXE_PATH=%INSTALL_DIR%\SeelenLite.exe"

echo [1/4] Cerrando instancias previas...
taskkill /F /IM SeelenLite.exe >nul 2>&1
timeout /t 1 /nobreak >nul

echo [2/4] Compilando e instalando en "%INSTALL_DIR%"...
dotnet publish "%~dp0SeelenLite.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "%INSTALL_DIR%"
if errorlevel 1 (
    echo.
    echo ERROR: No se pudo compilar/instalar SeelenLite.
    pause
    exit /b 1
)

echo [3/4] Configurando inicio automatico con Windows y acceso en Menu Inicio...
reg add "HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" /v "SeelenLite" /t REG_SZ /d "\"%EXE_PATH%\" --startup" /f >nul

powershell -NoProfile -Command "$ws = New-Object -ComObject WScript.Shell; $lnk = $ws.CreateShortcut(\"$env:APPDATA\Microsoft\Windows\Start Menu\Programs\SeelenLite.lnk\"); $lnk.TargetPath = '%EXE_PATH%'; $lnk.WorkingDirectory = '%INSTALL_DIR%'; $lnk.Description = 'SeelenLite - Escritorio ligero estilo macOS'; $lnk.Save(); $cfg = \"$env:APPDATA\SeelenLite\settings.json\"; if (Test-Path $cfg) { $j = Get-Content $cfg -Raw | ConvertFrom-Json; $j.StartWithWindows = $true; $j | ConvertTo-Json -Depth 5 | Set-Content $cfg -Encoding UTF8 }"

echo [4/4] Iniciando SeelenLite...
start "" "%EXE_PATH%"

echo.
echo ============================================
echo   SeelenLite instalado correctamente!
echo   - Ubicacion: %EXE_PATH%
echo   - Inicio con Windows: ACTIVADO
echo   - Atajo para salir: Ctrl + Alt + Q
echo ============================================
timeout /t 3 /nobreak >nul
