@echo off
rem AdeptXBBS for Windows - release build on Windows
rem Needs: .NET SDK (dotnet), Python 3 (for tools\genlang.py), Inno Setup 6 (ISCC.exe on PATH)
cd /d "%~dp0"
python tools\genlang.py
for %%A in (x86 x64) do (
  rmdir /s /q src\AdeptX.Core\obj src\AdeptX\obj src\AdeptNL\obj 2>nul
  rmdir /s /q dist\win-%%A 2>nul
  dotnet build src\AdeptX\AdeptX.csproj -c Release -p:Platform=%%A -p:PlatformTarget=%%A -o dist\win-%%A || exit /b 1
  dotnet build src\AdeptNL\AdeptNL.csproj -c Release -p:Platform=%%A -p:PlatformTarget=%%A -o dist\win-%%A || exit /b 1
  del /q dist\win-%%A\*.pdb 2>nul
  pushd installer & ISCC /Q /DARCH=%%A AdeptXBBS.iss & popd
)
dir dist
