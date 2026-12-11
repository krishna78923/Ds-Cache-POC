@echo off
setlocal

set REPO_URL=https://github.com/krishna78923/Ds-Cache-POC.git

:: Initialize git repo if not already one
if not exist ".git" (
    echo Initializing git repository...
    git init
)

:: Create a .gitignore to skip VS lock/build files if one doesn't exist
if not exist ".gitignore" (
    echo Creating .gitignore...
    (
        echo .vs/
        echo */.vs/
        echo bin/
        echo obj/
        echo */bin/
        echo */obj/
        echo *.user
        echo *.suo
    ) > .gitignore
)

:: Add remote if it doesn't already exist
git remote get-url origin >nul 2>&1
if %errorlevel%==0 (
    echo Remote "origin" already exists. Updating URL...
    git remote set-url origin %REPO_URL%
) else (
    echo Adding remote "origin"...
    git remote add origin %REPO_URL%
)

:: Stage all files
echo Staging files...
git add .

:: Commit
set /p COMMIT_MSG="Enter commit message (or press Enter for default): "
if "%COMMIT_MSG%"=="" set COMMIT_MSG=Initial commit

git commit -m "%COMMIT_MSG%"

:: Push to main branch
echo Pushing to origin...
git branch -M main
git push -u origin main

echo Done.
pause
endlocal