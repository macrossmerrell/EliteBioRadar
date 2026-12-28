# Recompiles the HLSL pixel shaders in this folder to the .ps bytecode WPF's ShaderEffect loads.
# The compiled .ps files are checked in, so a normal build never needs this - only run it after
# editing a .fx file. Uses fxc.exe from the Windows SDK when it is installed, and otherwise the
# same compiler as it ships with Windows (d3dcompiler_47.dll).
$ErrorActionPreference = "Stop"
$fxc = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter fxc.exe -ErrorAction SilentlyContinue |
       Where-Object { $_.FullName -match "\\x64\\" } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $fxc) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
public static class D3DPs
{
    [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, IntPtr len, string name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobPtr(IntPtr self);
    static byte[] Take(IntPtr blob)
    {
        if (blob == IntPtr.Zero) return new byte[0];
        IntPtr table = Marshal.ReadIntPtr(blob);
        var data = ((BlobPtr)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, 3 * IntPtr.Size), typeof(BlobPtr)))(blob);
        var size = ((BlobPtr)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, 4 * IntPtr.Size), typeof(BlobPtr)))(blob);
        var bytes = new byte[(int)size];
        Marshal.Copy(data, bytes, 0, bytes.Length);
        Marshal.Release(blob);
        return bytes;
    }
    public static void Compile(string fx, string ps)
    {
        var src = File.ReadAllBytes(fx);
        IntPtr code, errors;
        int hr = D3DCompile(src, (IntPtr)src.Length, fx, IntPtr.Zero, IntPtr.Zero, "main", "ps_3_0", 1u << 15, 0, out code, out errors);
        string messages = System.Text.Encoding.ASCII.GetString(Take(errors));
        if (hr < 0) throw new Exception(messages);
        File.WriteAllBytes(ps, Take(code));
    }
}
'@
}
Get-ChildItem $PSScriptRoot -Filter *.fx | ForEach-Object {
    $out = [IO.Path]::ChangeExtension($_.FullName, ".ps")
    if ($fxc) {
        & $fxc.FullName /nologo /T ps_3_0 /E main /O3 /Fo $out $_.FullName
        if ($LASTEXITCODE -ne 0) { throw "fxc failed for $($_.Name)" }
    } else {
        [D3DPs]::Compile($_.FullName, $out)
    }
    "compiled $($_.Name) -> $(Split-Path $out -Leaf)"
}
