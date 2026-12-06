using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Fabx.Core.Native;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Identity
{
    /// <summary>
    /// Authenticode check of a file: its embedded signature or, for Windows' own files, the
    /// catalog that signs it. Revocation is checked only from the local cache, so this never
    /// reaches the network.
    /// </summary>
    public static class FileSignature
    {
        /// <summary>Never throws: anything that cannot be checked counts as unsigned (untrusted).</summary>
        public static SignatureInfo Check(string path)
        {
            try
            {
                if (!File.Exists(path)) return SignatureInfo.Unsigned;
                var embedded = VerifyEmbedded(path);
                if (embedded is not null) return embedded;
                return VerifyCatalog(path, "SHA256") ?? VerifyCatalog(path, "SHA1") ?? SignatureInfo.Unsigned;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return SignatureInfo.Unsigned;
            }
        }

        // Returns null when the file has no embedded signature (so the catalog should be tried).
        private static SignatureInfo? VerifyEmbedded(string path)
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = path,
            };
            var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fileInfo, pFile, false);
                var result = Verify(WTD_CHOICE_FILE, pFile, out var signer);
                if (result == 0) return new SignatureInfo(SignatureState.Valid, signer);
                if (result is TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN) return null;
                return new SignatureInfo(SignatureState.Invalid, signer);
            }
            finally
            {
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
                Marshal.FreeHGlobal(pFile);
            }
        }

        // Returns null when no catalog on this PC lists the file's hash.
        private static SignatureInfo? VerifyCatalog(string path, string hashAlgorithm)
        {
            if (!CryptCATAdminAcquireContext2(out var catAdmin, IntPtr.Zero, hashAlgorithm, IntPtr.Zero, 0)) return null;
            var catInfo = IntPtr.Zero;
            try
            {
                byte[] hash;
                using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    uint size = 0;
                    CryptCATAdminCalcHashFromFileHandle2(catAdmin, file.SafeFileHandle, ref size, null, 0);
                    if (size == 0) return null;
                    hash = new byte[size];
                    if (!CryptCATAdminCalcHashFromFileHandle2(catAdmin, file.SafeFileHandle, ref size, hash, 0)) return null;
                }

                catInfo = CryptCATAdminEnumCatalogFromHash(catAdmin, hash, (uint)hash.Length, 0, IntPtr.Zero);
                if (catInfo == IntPtr.Zero) return null;

                var info = new CATALOG_INFO { cbStruct = (uint)Marshal.SizeOf<CATALOG_INFO>() };
                if (!CryptCATCatalogInfoFromContext(catInfo, ref info, 0)) return null;

                var catalog = new WINTRUST_CATALOG_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_CATALOG_INFO>(),
                    pcwszCatalogFilePath = info.wszCatalogFile,
                    pcwszMemberTag = string.Concat(hash.Select(b => b.ToString("X2"))),
                    pcwszMemberFilePath = path,
                    hCatAdmin = catAdmin,
                };
                var pCatalog = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_CATALOG_INFO>());
                try
                {
                    Marshal.StructureToPtr(catalog, pCatalog, false);
                    var result = Verify(WTD_CHOICE_CATALOG, pCatalog, out var signer);
                    return new SignatureInfo(result == 0 ? SignatureState.Valid : SignatureState.Invalid, signer);
                }
                finally
                {
                    Marshal.DestroyStructure<WINTRUST_CATALOG_INFO>(pCatalog);
                    Marshal.FreeHGlobal(pCatalog);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            finally
            {
                if (catInfo != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(catAdmin, catInfo, 0);
                CryptCATAdminReleaseContext(catAdmin, 0);
            }
        }

        private static int Verify(uint unionChoice, IntPtr pInfo, out string? signer)
        {
            var action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = unionChoice,
                pInfo = pInfo,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL,
            };
            var result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            signer = ReadSigner(data.hWVTStateData);
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return result;
        }

        // Leaf certificate of the first signer: CRYPT_PROVIDER_SGNR.pasCertChain[0].pCert.
        private static string? ReadSigner(IntPtr stateData)
        {
            if (stateData == IntPtr.Zero) return null;
            var provData = WTHelperProvDataFromStateData(stateData);
            if (provData == IntPtr.Zero) return null;
            var sgnr = WTHelperGetProvSignerFromChain(provData, 0, false, 0);
            if (sgnr == IntPtr.Zero) return null;

            const int csCertChainOffset = 12;   // DWORD cbStruct; FILETIME sftVerifyAsOf;
            const int pasCertChainOffset = 16;  // pointer, 8-byte aligned on x64
            const int pCertOffset = 8;          // CRYPT_PROVIDER_CERT: DWORD cbStruct; (pad) PCCERT_CONTEXT pCert;
            if (Marshal.ReadInt32(sgnr, csCertChainOffset) == 0) return null;
            var chain = Marshal.ReadIntPtr(sgnr, pasCertChainOffset);
            if (chain == IntPtr.Zero) return null;
            var cert = Marshal.ReadIntPtr(chain, pCertOffset);
            if (cert == IntPtr.Zero) return null;

            var size = CertGetNameString(cert, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, IntPtr.Zero, null, 0);
            if (size <= 1) return null;
            var name = new StringBuilder((int)size);
            CertGetNameString(cert, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, IntPtr.Zero, name, size);
            return name.ToString();
        }
    }
}
