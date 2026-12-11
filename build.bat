@echo off
rem Build PowerHUB.exe with the csc.exe that ships with Windows (.NET Framework 4)
setlocal
cd /d "%~dp0"
set CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo csc.exe not found
    exit /b 1
)

set SOURCES=
set SOURCES=%SOURCES% PowerHUB.cs
set SOURCES=%SOURCES% Core\AppModels.cs
set SOURCES=%SOURCES% Core\AppConfig.cs
set SOURCES=%SOURCES% Core\DeviceManager.cs
set SOURCES=%SOURCES% Core\Migration.cs
set SOURCES=%SOURCES% Devices\NativeHid.cs
set SOURCES=%SOURCES% Devices\HidDevice.cs
set SOURCES=%SOURCES% Devices\HidEnumerator.cs
set SOURCES=%SOURCES% Devices\BatteryProvider.cs
set SOURCES=%SOURCES% Devices\MchoseBatteryProvider.cs
set SOURCES=%SOURCES% Devices\AtkBatteryProvider.cs
set SOURCES=%SOURCES% Devices\StandardHidBatteryProvider.cs
set SOURCES=%SOURCES% Devices\HidBatteryCap.cs
set SOURCES=%SOURCES% Utils\Logger.cs
set SOURCES=%SOURCES% Utils\IniHelper.cs
set SOURCES=%SOURCES% UI\ThemeManager.cs

"%CSC%" /nologo /optimize+ /target:winexe /out:PowerHUB.exe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /resource:assets\fonts\Poppins-Bold.ttf,PowerHUB.Fonts.PoppinsBold.ttf /win32icon:assets\Icons\powerhub.ico /win32manifest:app.manifest %SOURCES%
if errorlevel 1 (
    echo Build FAILED
    exit /b 1
)
echo Build OK: PowerHUB.exe
endlocal
