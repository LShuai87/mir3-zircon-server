using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Library.Network
{
    /// <summary>
    /// Extends the existing length-prefixed ClientHash payload without changing the
    /// General packet IDs or layout, so legacy clients can be rejected cleanly.
    /// Bump Revision whenever a packet or its wire schema changes.
    /// </summary>
    public static class ProtocolCompatibility
    {
        public const int Revision = 3;
        private const int ExecutableHashLength = 16;
        private static readonly byte[] Signature = CreateSignature();

        private static byte[] CreateSignature()
        {
            using (SHA256 sha = SHA256.Create())
                return sha.ComputeHash(Encoding.UTF8.GetBytes("Zircon.Protocol/" + Revision.ToString(CultureInfo.InvariantCulture) + "/MapNpcDirectory"));
        }

        public static byte[] CreateVersionHash(byte[] executableHash)
        {
            if (executableHash == null || executableHash.Length != ExecutableHashLength)
                throw new ArgumentException("An MD5 executable hash is required.", nameof(executableHash));

            byte[] value = new byte[ExecutableHashLength + Signature.Length];
            Buffer.BlockCopy(executableHash, 0, value, 0, ExecutableHashLength);
            Buffer.BlockCopy(Signature, 0, value, ExecutableHashLength, Signature.Length);
            return value;
        }

        public static bool IsCompatible(byte[] versionHash, byte[] expectedExecutableHash, bool checkExecutable)
        {
            if (versionHash == null || versionHash.Length != ExecutableHashLength + Signature.Length)
                return false;

            for (int i = 0; i < Signature.Length; i++)
                if (versionHash[ExecutableHashLength + i] != Signature[i]) return false;

            if (!checkExecutable) return true;
            if (expectedExecutableHash == null || expectedExecutableHash.Length != ExecutableHashLength)
                return false;

            for (int i = 0; i < ExecutableHashLength; i++)
                if (versionHash[i] != expectedExecutableHash[i]) return false;

            return true;
        }
    }
}