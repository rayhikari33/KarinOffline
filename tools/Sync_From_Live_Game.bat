@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"

echo ============================================================
echo   Sync KarinOffline Catalog ^& New Bundles from Live Game
echo ============================================================

set "LIVE_ADDR=%USERPROFILE%\AppData\LocalLow\EXNOA\maokarinx_ap\com.unity.addressables"
set "OFFLINE_AA=%~dp0karinrpgx_Data\StreamingAssets\aa"

if not exist "%LIVE_ADDR%" (
    echo ERROR: Live game Addressables folder not found:
    echo   %LIVE_ADDR%
    pause
    exit /b 1
)

for /f "delims=" %%F in ('dir /b /o-d "%LIVE_ADDR%\catalog_*.json" 2^>nul') do (
    set "LATEST_CAT=%%F"
    goto :found_cat
)

echo ERROR: No catalog_*.json found in %LIVE_ADDR%
pause
exit /b 1

:found_cat
echo Copying latest catalog: %LATEST_CAT%
copy /Y "%LIVE_ADDR%\%LATEST_CAT%" "%OFFLINE_AA%\catalog.json" >nul
echo.
echo Patching settings.json for portable offline catalog loading...
python setup_offline_catalog.py
echo.
echo Downloading any newly added bundles...
python download_missing_bundles.py --workers 12
echo.
echo Extracting any newly added Japanese scene titles...
python extract_all_titles.py
echo.
echo Sync complete!
pause
