# SeelenLite

Interfaz ligera de escritorio para **Windows 10 / 11** inspirada en **Seelen UI** y **macOS**, construida de forma 100 % nativa en **C# + WPF (.NET 10)** sin WebView2 ni Chromium para reducir drásticamente el consumo de RAM y CPU.

---

## Características principales

- **Barra superior flotante (estilo píldoras glassmorphism):**
  - **Izquierda:** menú de usuario (`****`), **3 botones de macOS** (🔴 cerrar, 🟡 minimizar, 🟢 maximizar/restaurar ventana activa), ícono y título de la aplicación activa.
  - **Centro:** reloj y fecha en español con **Calendario desplegable propio** (reloj en vivo con segundos, número de semana y navegación por meses).
  - **Derecha (cada ícono con su propia ventana flotante):**
    - **Teclado (`ESP`):** lista de distribuciones instaladas y cambio instantáneo.
    - **Bluetooth:** dispositivos emparejados/conectados y accesos rápidos.
    - **Red (`Wi-Fi / Ethernet`):** estado de conexión, adaptador, velocidad e IPv4.
    - **Volumen:** controles de altavoz y micrófono, presets rápidos (`0 %`–`100 %`) y ajuste directo con la rueda del mouse sobre el ícono.
    - **Energía / Batería:** estado de corriente/batería, cambio de planes de energía (*Ahorro*, *Equilibrado*, *Alto rendimiento*) y botones de energía.
    - **Notificaciones:** acceso rápido al Centro de notificaciones (`Win + N`) y modo *No molestar*.
    - **Acceso fácil (Control Center):** Bluetooth, Wi-Fi, Punto de acceso, HDR, **Modo oscuro** real, Cuidado de los ojos, Brillo de monitor (DDC/CI), Audio y acceso a la configuración de SeelenLite (`⚙`).
- **Dock estilo macOS con auto-ocultado:**
  - Permanece oculto mientras trabajas para que tus ventanas maximizadas usen **toda la pantalla** debajo de la barra superior (sin franja vacía abajo).
  - Al acercar el mouse al **borde inferior**, aparece suavemente con efecto lupa, apps ancladas + abiertas en tiempo real, Papelera de reciclaje y menú contextual (anclar/desanclar/cerrar).
- **Ventana de personalización integrada (`⚙`):**
  - Paletas de tema (*Catppuccin*, *macOS Oscuro*, *Azul Océano*, *Monocromo*), opacidad, tamaño y zoom del Dock, módulos visibles, apps ancladas, monitor de RAM en vivo e **inicio automático con Windows**.

---

## Requisitos

- **Sistema operativo:** Windows 10 (1903+) o Windows 11 (x64).
- **Runtime / SDK:** [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (o **.NET 10 SDK** si deseas compilarlo desde el código fuente).

---

## Cómo ejecutarlo (uso rápido)

Si el proyecto ya está compilado:

1. Haz doble clic en **`Iniciar_SeelenLite.bat`** en la raíz del proyecto, **o** ejecuta directamente:
   ```text
   bin\Release\net10.0-windows\SeelenLite.exe
   ```
2. Al abrirse:
   - Se mostrará la barra superior y el Dock inferior (el Dock se ocultará suavemente cuando no pases el mouse por el borde inferior).
   - La barra de tareas nativa de Windows se ocultará automáticamente y tus ventanas maximizadas ocuparán toda la pantalla debajo de la barra superior.

---

## Cómo compilar e instalar desde el código fuente

### 1. Compilar en modo Release
Abre PowerShell o Terminal en la carpeta del proyecto (`d:\Seelen jh`) y ejecuta:

```powershell
dotnet build -c Release
```

El ejecutable quedará generado en:
```text
bin\Release\net10.0-windows\SeelenLite.exe
```

### 2. Instalar para uso permanente (opcional)
Si deseas mover la app a una carpeta fija (por ejemplo `C:\Apps\SeelenLite`) o generar una versión lista para llevar sin depender de la carpeta de desarrollo:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -o "C:\Apps\SeelenLite"
```

> Si prefieres un ejecutable totalmente independiente (que incluya .NET sin necesitar tenerlo instalado en otra PC):
> ```powershell
> dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o "C:\Apps\SeelenLite"
> ```

### 3. Activar inicio automático con Windows
1. Abre **Acceso fácil** (último botón arriba a la derecha) → haz clic en **`⚙` (Ajustes)**.
2. Activa la opción **«Iniciar SeelenLite automáticamente con Windows»**.

*(La configuración se guarda automáticamente en `%AppData%\SeelenLite\settings.json`.)*

---

## Cómo salir y restaurar la barra de tareas de Windows

SeelenLite restaura automáticamente tu barra de tareas original y el área de trabajo al cerrarse. Tienes **4 formas** de salir en cualquier momento:

1. **Atajo rápido global:** presiona **`Ctrl + Alt + Q`** desde cualquier ventana.
2. **Menú de usuario:** haz clic en tu nombre (esquina superior izquierda) → **Salir de SeelenLite (restaurar barra)**.
3. **Panel de Acceso fácil:** botón **Energía (`⏻`)** → **Salir de SeelenLite**.
4. **Script de emergencia:** haz doble clic en **`Restaurar_Barra_Windows.bat`** (cierra el proceso y restaura la barra nativa de Windows al instante).

---

## Estructura del proyecto

```text
Seelen jh/
├── App.xaml / App.xaml.cs            # Arranque, estilos globales glass, ciclo de vida y bandeja
├── SeelenLite.csproj                 # Configuración del proyecto .NET 10 WPF
├── Iniciar_SeelenLite.bat            # Lanzador rápido
├── Restaurar_Barra_Windows.bat       # Restauración de emergencia de la barra de Windows
├── Models/
│   └── AppSettings.cs                # Persistencia JSON y registro de inicio con Windows
├── Native/
│   ├── Win32.cs                      # APIs nativas (DWM, AppBar, taskbar, hotkeys, monitor)
│   └── CoreAudio.cs                  # Control nativo COM de volumen (altavoces y micrófono)
├── Services/
│   ├── SystemStatusService.cs        # Teclados, Bluetooth, red, energía/batería y tema oscuro
│   ├── WindowTrackerService.cs       # Seguimiento de ventana activa y ventanas abiertas
│   └── IconHelper.cs                 # Extracción y caché acotada de íconos
└── Views/
    ├── TopBarWindow.xaml(.cs)        # Barra superior + 3 puntos macOS + píldoras de estado
    ├── DockWindow.xaml(.cs)          # Dock estilo macOS con lupa y auto-ocultado
    ├── QuickFlyoutWindow.xaml(.cs)   # Ventanas flotantes para teclado, BT, red, audio, energía y notif.
    ├── CalendarPopupWindow.xaml(.cs) # Calendario desplegable debajo del reloj
    ├── ControlCenterWindow.xaml(.cs) # Panel de Acceso fácil
    └── SettingsWindow.xaml(.cs)      # Ventana de personalización y monitor de RAM
```

---
---

## Solución de problemas

- **No aparece la barra nativa de Windows tras un cierre forzado:** ejecuta **`Restaurar_Barra_Windows.bat`**.
- **Registro de errores:** si ocurre alguna excepción inesperada, se registra automáticamente en `%AppData%\SeelenLite\error.log`.
- **Restablecer configuración por defecto:** cierra SeelenLite (`Ctrl + Alt + Q`), borra `%AppData%\SeelenLite\settings.json` y vuelve a iniciarlo.
