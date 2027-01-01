@echo off
cd /d "%~dp0"
echo ============================================================
echo   Karin RPG X Offline Archive - Missing Bundle Downloader
echo ============================================================
python download_missing_bundles.py --workers 12
echo.
pause
