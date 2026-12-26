# Builds dist\Icebound (the app) and dist\IceboundSetup.exe (the installer)
# using only the C# compiler that ships with Windows.
# lib\ holds Microsoft's signed WebView2 files (NuGet package Microsoft.Web.WebView2 1.0.4443.33).
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$out = 'dist\Icebound'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force "$out\web" | Out-Null
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
# Compile the drawing code first; it is stored inside the app.
New-Item -ItemType Directory -Force build | Out-Null
& "$fx\csc.exe" /nologo /platform:x64 /out:build\ShaderBuild.exe tools\ShaderBuild.cs
if ($LASTEXITCODE) { throw 'Shader tool build failed' }
& .\build\ShaderBuild.exe host\shaders.hlsl build\shaders.bin
if ($LASTEXITCODE) { throw 'Shaders failed' }

& "$fx\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /resource:build\shaders.bin,shaders.bin "/out:$out\Icebound.exe" /win32icon:host\icebound.ico /win32manifest:host\app.manifest `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "/r:$fx\System.Runtime.dll" `
  /r:lib\Microsoft.Web.WebView2.Core.dll /r:lib\Microsoft.Web.WebView2.WinForms.dll `
  host\Program.cs host\Native.cs host\DesktopIcons.cs host\Gpu.cs host\Renderer.cs
if ($LASTEXITCODE) { throw 'App build failed' }
Copy-Item lib\*.dll, lib\WebView2-LICENSE.txt $out -Force
Copy-Item host\app.config "$out\Icebound.exe.config" -Force
Copy-Item web\* "$out\web" -Force
Write-Host "Built $out\Icebound.exe"

# The installer carries the whole app folder inside itself.
$zip = Join-Path $PSScriptRoot 'dist\payload.zip'
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path $out).Path, $zip)
& "$fx\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /out:dist\IceboundSetup.exe /win32icon:host\icebound.ico /win32manifest:host\app.manifest `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  /resource:dist\payload.zip,payload.zip /resource:host\banner.png,banner.png host\Setup.cs
if ($LASTEXITCODE) { throw 'Installer build failed' }
Remove-Item $zip
Write-Host 'Built dist\IceboundSetup.exe'
