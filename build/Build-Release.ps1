[CmdletBinding()]
param(
 [Parameter(Mandatory=$true)][ValidatePattern('^[\p{L}\p{N} .,_&()\-]{2,100}$')][string]$Publisher,
 [string]$UpdateUrl='',
 [string]$CertificateThumbprint='',
 [string]$TimestampUrl='http://timestamp.digicert.com',
 [switch]$AllowUnsigned
)
$ErrorActionPreference='Stop'
if($env:OS -ne 'Windows_NT'){throw 'Run on Windows only.'}
if(!$CertificateThumbprint -and !$AllowUnsigned){throw 'Supply a signing certificate or explicitly select -AllowUnsigned for a private test build.'}
if($UpdateUrl){$uri=[uri]$UpdateUrl; if(!$uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.UserInfo -or $UpdateUrl -match '["\s\\]'){throw 'Use an official HTTPS release page URL.'}}
$root=Split-Path $PSScriptRoot -Parent
Set-Location $root
$work=Join-Path $root 'build-output'
$release=Join-Path $root 'release'
foreach($p in @($work,$release)){if(Test-Path $p){Remove-Item $p -Recurse -Force}; New-Item -ItemType Directory $p | Out-Null}
$raw=New-Item -ItemType Directory (Join-Path $work 'raw')
$payload=New-Item -ItemType Directory (Join-Path $work 'payload')
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if(!(Test-Path "$fx\csc.exe")){ $fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$xaml="$fx\System.Xaml.dll"; if(!(Test-Path $xaml)){$xaml="$fx\WPF\System.Xaml.dll"}
$http="$fx\System.Net.Http.dll"; if(!(Test-Path $http)){$http=(Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Net.Http" -Filter System.Net.Http.dll -Recurse | Select-Object -First 1).FullName}
$copyright="Copyright (c) 2026 $Publisher. All rights reserved."
@"
using System.Reflection;
[assembly: AssemblyTitle("Afterglow")]
[assembly: AssemblyProduct("Afterglow Desktop")]
[assembly: AssemblyCompany("$Publisher")]
[assembly: AssemblyCopyright("$copyright")]
[assembly: AssemblyVersion("2.1.21.0")]
[assembly: AssemblyFileVersion("2.1.21.0")]
internal static class ReleaseInfo {
 internal const string Copyright = "$copyright";
 internal const string UpdateUrl = "$UpdateUrl";
}
"@ | Set-Content "$work\ReleaseInfo.cs" -Encoding UTF8
(Get-Content LICENSE.template.txt -Raw).Replace('@OWNER@',$Publisher) | Set-Content "$work\LICENSE.txt" -Encoding UTF8
$exe="$($raw.FullName)\Afterglow.exe"
$cs=@(Get-ChildItem App -Filter *.cs | ForEach-Object FullName)+@("$work\ReleaseInfo.cs")
& "$fx\csc.exe" /nologo /target:winexe /optimize+ /platform:anycpu /utf8output "/out:$exe" /win32icon:App/Afterglow.ico /win32manifest:App/Afterglow.manifest /resource:App/Window.xaml,Afterglow.Window.xaml /resource:App/Afterglow.ico,Afterglow.Icon.ico "/r:$fx\WPF\PresentationFramework.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\WindowsBase.dll" "/r:$xaml" "/r:$http" /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll @cs
if($LASTEXITCODE -ne 0 -or !(Test-Path $exe)){throw 'Compile failed.'}
function Test-App($file){$p=Start-Process -FilePath $file -ArgumentList '--smoke-test' -PassThru; if(!$p.WaitForExit(30000)){$p.Kill();throw 'Smoke test timed out'}; if($p.ExitCode -ne 0){throw "Smoke test failed: $file"}}
Test-App $exe
$tools=Join-Path $work 'tools'
& dotnet tool install Obfuscar.GlobalTool --version 2.2.50 --tool-path $tools
if($LASTEXITCODE -ne 0){throw 'Obfuscator installation failed.'}
# Protect settings DTOs, WinRT/reflection, WPF UI, native methods and generated code.
# Only the pure Lyrics parser is eligible for type/member renaming in this initial conservative profile.
[xml]$config=Get-Content build/obfuscar.xml
$config.Obfuscator.Var | ForEach-Object {if($_.name -eq 'InPath'){$_.value=$raw.FullName};if($_.name -eq 'OutPath'){$_.value=$payload.FullName}}
$config.Obfuscator.Module.file=$exe
foreach($path in @($fx,"$fx\WPF",(Split-Path $http),"${env:ProgramFiles(x86)}\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8")){if(Test-Path $path){$node=$config.CreateElement('AssemblySearchPath');$node.SetAttribute('path',$path);[void]$config.Obfuscator.InsertBefore($node,$config.Obfuscator.Module)}}
$config.Save("$work\obfuscar.xml")
& "$tools\obfuscar.console.exe" "$work\obfuscar.xml"
if($LASTEXITCODE -ne 0 -or !(Test-Path "$($payload.FullName)\Afterglow.exe")){throw 'Obfuscation failed. No installer produced.'}
$protected="$($payload.FullName)\Afterglow.exe"
Test-App $protected
function Sign-File($file){
 if(!$CertificateThumbprint){return}
 $sign=(Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse | Where-Object {$_.Directory.Name -eq 'x64'} | Sort-Object FullName -Descending | Select-Object -First 1).FullName
 if(!$sign){throw 'Windows SDK SignTool not found.'}
 & $sign sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $file
 if($LASTEXITCODE -ne 0){throw 'Signing failed.'}
 & $sign verify /pa $file
 if($LASTEXITCODE -ne 0){throw 'Signature verification failed.'}
}
Sign-File $protected
$iscc="${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if(!(Test-Path $iscc)){$iscc=(Get-Command ISCC.exe -ErrorAction Stop).Source}
& $iscc "/DPublisher=$Publisher" "$root\build\Afterglow.iss"
$setup=Join-Path $release 'Afterglow-Setup.exe'
if($LASTEXITCODE -ne 0 -or !(Test-Path $setup)){throw 'Installer build failed.'}
Sign-File $setup
# Public output allowlist: installer and integrity checksum only.
$hash=(Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  Afterglow-Setup.exe" | Set-Content "$release\SHA256.txt" -Encoding ASCII
Write-Host "Installer created: $setup. Complete interactive acceptance tests before publishing."
