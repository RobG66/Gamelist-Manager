using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Gamelist_Manager.Classes.Helpers
{
    internal static class ChecksumHelper
    {
        private static readonly uint[] CrcTable = CreateCrcTable();

        private static uint[] CreateCrcTable()
        {
            const uint poly = 0xEDB88320;
            var table = new uint[256];

            for (uint i = 0; i < table.Length; i++)
            {
                var crc = i;
                for (var j = 0; j < 8; j++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;
                }
                table[i] = crc;
            }

            return table;
        }

        public static async Task<(string Md5, string Crc32)> CalculateChecksumsAsync(
            string filePath, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[65536];
                uint crc = uint.MaxValue;
                int count;
                while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    md5.AppendData(buffer, 0, count);
                    for (int i = 0; i < count; i++)
                        crc = (crc >> 8) ^ CrcTable[(crc ^ buffer[i]) & 0xFF];
                }

                return (Convert.ToHexString(md5.GetHashAndReset()), (~crc).ToString("X8"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
            {
                // As before, unavailable checksums allow a filename/size lookup.
                return (string.Empty, string.Empty);
            }
        }
    }
}
