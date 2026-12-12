@echo off
setlocal
set "D=C:\VirtualDisplayDriver"
set "SRC=%~1"
set "FLAG=%~2"
if not exist "%D%" mkdir "%D%"
if exist "%FLAG%" (
  rem A previous Dual LCD seed already recorded whether an original file existed.
) else if exist "%D%\vdd_settings.xml" (
  if not exist "%D%\vdd_settings.xml.dual-lcd-backup" (
    copy "%D%\vdd_settings.xml" "%D%\vdd_settings.xml.dual-lcd-backup"
    if errorlevel 1 exit /b 2
  )
  echo original>"%FLAG%"
) else (
  echo no-original>"%FLAG%"
)
copy /Y "%SRC%" "%D%\vdd_settings.xml"
if errorlevel 1 exit /b 1
exit /b 0
