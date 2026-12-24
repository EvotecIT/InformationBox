using System;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace InformationBox.Services;

/// <summary>
/// Reads the user principal name Windows keeps for the current sign-in. Needs no network.
/// </summary>
internal static class SignInName
{
    private const int TokenStatistics = 10;
    private const int TokenStatisticsSize = 56;
    private const int AuthenticationIdOffset = 8;

    /// <summary>
    /// Returns the user principal name, or null for a local account or when Windows doesn't provide it.
    /// </summary>
    internal static string? TryGet()
    {
        var session = IntPtr.Zero;
        try
        {
            var statistics = new byte[TokenStatisticsSize];
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (!GetTokenInformation(identity.Token, TokenStatistics, statistics, statistics.Length, out _))
                {
                    return null;
                }
            }

            var logonId = BitConverter.ToInt64(statistics, AuthenticationIdOffset);
            if (LsaGetLogonSessionData(ref logonId, out session) != 0 || session == IntPtr.Zero)
            {
                return null;
            }

            var upn = Marshal.PtrToStructure<LogonSessionData>(session).Upn;
            var name = upn.Buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(upn.Buffer, upn.Length / 2);
            return name is not null && name.Contains('@') ? name : null;
        }
        catch (Exception ex)
        {
            Logger.Error("The sign-in name could not be read", ex);
            return null;
        }
        finally
        {
            if (session != IntPtr.Zero)
            {
                _ = LsaFreeReturnBuffer(session);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    // The leading part of SECURITY_LOGON_SESSION_DATA, up to the field needed here.
    [StructLayout(LayoutKind.Sequential)]
    private struct LogonSessionData
    {
        public uint Size;
        public uint LogonIdLow;
        public int LogonIdHigh;
        public LsaString UserName;
        public LsaString LogonDomain;
        public LsaString AuthenticationPackage;
        public uint LogonType;
        public uint Session;
        public IntPtr Sid;
        public long LogonTime;
        public LsaString LogonServer;
        public LsaString DnsDomainName;
        public LsaString Upn;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, byte[] information, int length, out int returned);

    [DllImport("secur32.dll")]
    private static extern int LsaGetLogonSessionData(ref long logonId, out IntPtr sessionData);

    [DllImport("secur32.dll")]
    private static extern int LsaFreeReturnBuffer(IntPtr buffer);
}
