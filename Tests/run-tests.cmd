@echo off
rem Build and run the hardware smoke test.
setlocal
set CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo csc.exe not found
    exit /b 1
)

set ROOT=%~dp0..
set SOURCES=%ROOT%\Tests\DeviceSmokeTest.cs
set SOURCES=%SOURCES% %ROOT%\Core\AppModels.cs
set SOURCES=%SOURCES% %ROOT%\Core\DeviceManager.cs
set SOURCES=%SOURCES% %ROOT%\Core\AppConfig.cs
set SOURCES=%SOURCES% %ROOT%\Devices\NativeHid.cs
set SOURCES=%SOURCES% %ROOT%\Devices\HidDevice.cs
set SOURCES=%SOURCES% %ROOT%\Devices\HidEnumerator.cs
set SOURCES=%SOURCES% %ROOT%\Devices\BatteryProvider.cs
set SOURCES=%SOURCES% %ROOT%\Devices\MchoseBatteryProvider.cs
set SOURCES=%SOURCES% %ROOT%\Devices\AtkBatteryProvider.cs
set SOURCES=%SOURCES% %ROOT%\Devices\StandardHidBatteryProvider.cs
set SOURCES=%SOURCES% %ROOT%\Devices\HidBatteryCap.cs
set SOURCES=%SOURCES% %ROOT%\Utils\Logger.cs
set SOURCES=%SOURCES% %ROOT%\Utils\IniHelper.cs

"%CSC%" /nologo /optimize+ /out:"%ROOT%\Tests\DeviceSmokeTest.exe" %SOURCES%
if errorlevel 1 (
    echo Test build FAILED
    exit /b 1
)

"%ROOT%\Tests\DeviceSmokeTest.exe" %*
endlocal
