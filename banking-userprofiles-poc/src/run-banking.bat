@echo off
setlocal
REM Put this file INSIDE the folder that contains the Banking.UserProfiles.* folders.
cd /d "%~dp0"

REM ---- edit here if your project names/order differ ----
set P=Banking.UserProfiles
set SEEDER=%P%.Seeder
set SILO=%P%.SiloHost
set API=%P%.Api
set CLIENT=%P%.Client
set CONSUMER=%P%.Consumer
REM -------------------------------------------------------

where dotnet >nul 2>nul
if errorlevel 1 ( echo .NET SDK not found. Install .NET 8 SDK. & pause & exit /b 1 )

for %%X in (%SEEDER% %SILO% %API% %CLIENT% %CONSUMER%) do (
  if not exist "%%X" ( echo Folder %%X not found next to this bat file. & pause & exit /b 1 )
)

echo [1/6] Building all runnable projects...
for %%X in (%SEEDER% %SILO% %API% %CLIENT% %CONSUMER%) do (
  echo   building %%X
  dotnet build "%%X" --nologo -v q
  if errorlevel 1 ( echo BUILD FAILED in %%X - see errors above. & pause & exit /b 1 )
)

echo [2/6] Running Seeder (creates the sample users, waits until it finishes)...
dotnet run --no-build --project "%SEEDER%"
if errorlevel 1 ( echo Seeder failed. & pause & exit /b 1 )

echo [3/6] Starting SiloHost (Orleans node)...
start "SiloHost" cmd /k dotnet run --no-build --project "%SILO%"
timeout /t 15 >nul

echo [4/6] Starting Api...
start "Api" cmd /k dotnet run --no-build --project "%API%"
timeout /t 6 >nul

echo [5/6] Starting Client...
start "Client" cmd /k dotnet run --no-build --project "%CLIENT%"

echo [6/6] Starting Consumer...
start "Consumer" cmd /k dotnet run --no-build --project "%CONSUMER%"

echo.
echo Started. Look at each window for the URL it is listening on
echo ("Now listening on: http://localhost:xxxx"), or check
echo   %API%\Properties\launchSettings.json
echo Run stop-banking.bat to shut everything down.
pause
