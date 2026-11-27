@echo off
rem Builds a single self-contained RbxMulti.exe into .\dist  (no .NET install needed to RUN it).
rem Requires the .NET 8 SDK to BUILD: https://dotnet.microsoft.com/download/dotnet/8.0
setlocal
cd /d "%~dp0"
where dotnet >nul 2>&1 || (echo .NET 8 SDK not found. Install it, then run this again. & pause & exit /b 1)
dotnet publish RbxMulti.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
if errorlevel 1 (echo BUILD FAILED, paste the errors to VXNQR & pause & exit /b 1)
echo.
echo Done: %~dp0dist\RbxMulti.exe
echo Try:  dist\RbxMulti.exe add Main1
pause
