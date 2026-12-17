using System.Runtime.InteropServices;

namespace CobiHw.App.Interop;

/// <summary>Local group membership, for the FPS permission.</summary>
internal static partial class Netapi32
{
    /// <summary>The call succeeded.</summary>
    public const int Success = 0;

    /// <summary>ERROR_MEMBER_NOT_IN_ALIAS: the account wasn't in the group.</summary>
    public const int MemberNotInGroup = 1377;

    /// <summary>ERROR_MEMBER_IN_ALIAS: the account was already in the group.</summary>
    public const int MemberInGroup = 1378;

    /// <summary>Adds members to a local group; <paramref name="members"/> points to LOCALGROUP_MEMBERS_INFO_0 entries (one SID pointer each).</summary>
    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int NetLocalGroupAddMembers(string? serverName, string groupName, int level, nint members, int count);

    /// <summary>Removes members from a local group; same layout as <see cref="NetLocalGroupAddMembers"/>.</summary>
    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int NetLocalGroupDelMembers(string? serverName, string groupName, int level, nint members, int count);
}
