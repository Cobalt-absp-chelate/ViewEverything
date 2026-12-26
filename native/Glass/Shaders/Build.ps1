$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;

public static class GlassShaderCompiler
{
    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Blob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] UIntPtr GetBufferSize();
    }

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, UIntPtr length, string name, IntPtr defines, IntPtr include,
        string entry, string target, int flags, int effectFlags,
        [MarshalAs(UnmanagedType.Interface)] out Blob shader, [MarshalAs(UnmanagedType.Interface)] out Blob diagnostics);

    public static void Compile(string input, string output, string target)
    {
        byte[] source = File.ReadAllBytes(input);
        Blob shader, diagnostics;
        int result = D3DCompile(source, (UIntPtr)source.Length, input, IntPtr.Zero, IntPtr.Zero,
            "Glass", target, 1 << 15, 0, out shader, out diagnostics);
        try
        {
            if (result < 0)
            {
                string message = diagnostics == null ? Marshal.GetExceptionForHR(result).Message :
                    Marshal.PtrToStringAnsi(diagnostics.GetBufferPointer());
                throw new InvalidOperationException(message);
            }

            byte[] binary = new byte[checked((int)shader.GetBufferSize().ToUInt64())];
            Marshal.Copy(shader.GetBufferPointer(), binary, 0, binary.Length);
            File.WriteAllBytes(output, binary);
        }
        finally
        {
            if (shader != null) Marshal.ReleaseComObject(shader);
            if (diagnostics != null) Marshal.ReleaseComObject(diagnostics);
        }
    }
}
'@

[GlassShaderCompiler]::Compile(
    (Join-Path $PSScriptRoot 'LiquidGlass.hlsl'),
    (Join-Path $PSScriptRoot 'LiquidGlass.ps'),
    'ps_3_0')
[GlassShaderCompiler]::Compile(
    (Join-Path $PSScriptRoot 'LiquidGlassFallback.hlsl'),
    (Join-Path $PSScriptRoot 'LiquidGlassFallback.ps'),
    'ps_2_0')
