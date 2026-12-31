# Stamp only the staged Rust executable. No Windows SDK or changes to Cargo's cache.
param([Parameter(Mandatory)][string]$Path,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference='Stop'
if(!('SkydiveBuild.VersionStamp' -as [type])){
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace SkydiveBuild {
public static class VersionStamp {
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string file, IntPtr ignored,uint flags);
    [DllImport("kernel32",SetLastError=true)] static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr FindResourceW(IntPtr module,IntPtr name,IntPtr type);
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr LoadResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr LockResource(IntPtr handle);
    [DllImport("kernel32",SetLastError=true)] static extern uint SizeofResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32",SetLastError=true,CharSet=CharSet.Unicode)] static extern IntPtr BeginUpdateResource(string path,bool deleteExisting);
    [DllImport("kernel32",SetLastError=true)] static extern bool UpdateResourceW(IntPtr edit,IntPtr type,IntPtr name,ushort language,IntPtr data,uint size);
    [DllImport("kernel32",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool EndUpdateResource(IntPtr edit,bool discard);
    static IntPtr Valid(IntPtr p){if(p==IntPtr.Zero)throw new Win32Exception();return p;}
    public static void Apply(string source,string target) {
        var module=Valid(LoadLibraryEx(source,IntPtr.Zero,2));
        try{
            var name=new IntPtr(1);var type=new IntPtr(16);
            var resource=Valid(FindResourceW(module,name,type));
            var ptr=Valid(LockResource(Valid(LoadResource(module,resource))));
            var edit=Valid(BeginUpdateResource(target,false));
            if(!UpdateResourceW(edit,type,name,0,ptr,SizeofResource(module,resource))){
                var error=new Win32Exception();EndUpdateResource(edit,true);throw error;
            }
            if(!EndUpdateResource(edit,false))throw new Win32Exception();
        } finally { FreeLibrary(module); }
    }
}
}
'@
}
$folder=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('SkyStamp-'+[guid]::NewGuid().ToString('N')))).FullName
try{
    $fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $stub=Join-Path $folder 'SkydiveService.exe'
    @"
using System.Reflection;
[assembly:AssemblyVersion("$Version")]
[assembly:AssemblyFileVersion("$Version")]
[assembly:AssemblyProduct("Skydive Service")]
[assembly:AssemblyTitle("Skydive Service")]
class Stamp { static void Main(){} }
"@ |Set-Content -LiteralPath "$folder\Stamp.cs" -Encoding utf8
    & "$fx\csc.exe" /nologo /target:winexe "/out:$stub" "$folder\Stamp.cs"
    if($LASTEXITCODE -ne 0){throw 'Cannot create VERSIONINFO'}
    [SkydiveBuild.VersionStamp]::Apply($stub,[IO.Path]::GetFullPath($Path))
    if([Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion -ne $Version){throw 'Version mismatch after stamping'}
}finally{
    [IO.File]::Delete("$folder\SkydiveService.exe")
    [IO.File]::Delete("$folder\Stamp.cs")
    [IO.Directory]::Delete($folder,$false)
}
