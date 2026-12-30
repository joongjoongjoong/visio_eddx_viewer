using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EddxViewer.Shared;
using EddxViewer.Viewers;
using Microsoft.Win32;

namespace EddxViewer.Tests
{
    internal static class RecentFilesTests
    {
        private sealed class InMemoryRecentFilesBackend : IRecentFilesBackend
        {
            private List<string> _entries = new List<string>();

            public IReadOnlyList<string> ReadAll()
            {
                return _entries.ToList();
            }

            public void WriteAll(IReadOnlyList<string> entries)
            {
                _entries = entries != null ? entries.ToList() : new List<string>();
            }

            public void Clear()
            {
                _entries.Clear();
            }

            public IReadOnlyList<string> Update(Func<IReadOnlyList<string>, IReadOnlyList<string>> mutator)
            {
                IReadOnlyList<string> next = mutator(ReadAll()) ?? Array.Empty<string>();
                WriteAll(next);
                return next;
            }
        }

        public static void VerifyRecentFilesMruDeduplicationFilteringAndEviction()
        {
            TestAssert.Equal(5, RecentFilesStore.DefaultMaxCount, "DefaultMaxCount must be 5.");
            TestAssert.Equal(
                @"Software\EddxViewer\RecentFiles",
                RecentFilesStore.DefaultRegistrySubKeyPath,
                "DefaultRegistrySubKeyPath must target HKCU\\Software\\EddxViewer\\RecentFiles.");

            var backend = new InMemoryRecentFilesBackend();
            var store = new RecentFilesStore(backend, RecentFilesStore.DefaultMaxCount, DiagramViewerDispatcher.IsSupportedFile);

            // 1. Empty store returns empty list.
            TestAssert.Equal(0, store.Load().Count, "New store must start empty.");

            string f1 = Path.GetFullPath(@"C:\Work\one.eddx");
            string f2 = Path.GetFullPath(@"C:\Work\two.vsdx");
            string f3 = Path.GetFullPath(@"C:\Work\three.eddx");
            string f4 = Path.GetFullPath(@"C:\Work\four.vsdx");
            string f5 = Path.GetFullPath(@"C:\Work\five.eddx");
            string f6 = Path.GetFullPath(@"C:\Work\six.vsdx");

            // 2. MRU insertion order.
            store.Record(f1);
            store.Record(f2);
            store.Record(f3);
            store.Record(f4);
            store.Record(f5);
            IReadOnlyList<string> afterFive = store.Load();
            TestAssert.Equal(5, afterFive.Count, "Expected 5 recent files.");
            TestAssert.Equal(f5, afterFive[0]);
            TestAssert.Equal(f4, afterFive[1]);
            TestAssert.Equal(f3, afterFive[2]);
            TestAssert.Equal(f2, afterFive[3]);
            TestAssert.Equal(f1, afterFive[4]);

            // 3. Eviction when recording 6th item.
            store.Record(f6);
            IReadOnlyList<string> afterSix = store.Load();
            TestAssert.Equal(5, afterSix.Count, "Recent files must stay capped at 5.");
            TestAssert.Equal(f6, afterSix[0]);
            TestAssert.Equal(f5, afterSix[1]);
            TestAssert.Equal(f4, afterSix[2]);
            TestAssert.Equal(f3, afterSix[3]);
            TestAssert.Equal(f2, afterSix[4]);

            // 4. Case-insensitive deduplication moves item to front.
            store.Record(@"c:\work\TWO.VSDX");
            IReadOnlyList<string> afterDup = store.Load();
            TestAssert.Equal(5, afterDup.Count, "Duplicate entry must not increase count.");
            TestAssert.Equal(@"c:\work\TWO.VSDX", afterDup[0]);
            TestAssert.Equal(f6, afterDup[1]);
            TestAssert.Equal(f5, afterDup[2]);
            TestAssert.Equal(f4, afterDup[3]);
            TestAssert.Equal(f3, afterDup[4]);

            // 5. Unsupported extensions & control characters rejected.
            store.Record(@"C:\Work\legacy.vsd");
            store.Record(@"C:\Work\image.png");
            store.Record("C:\\Work\\bad\0path.eddx");
            store.Record("C:\\Work\\bad\r\npath.vsdx");
            store.Record("   ");
            IReadOnlyList<string> afterInvalid = store.Load();
            TestAssert.Equal(5, afterInvalid.Count, "Invalid entries must be ignored.");
            TestAssert.Equal(f6, afterInvalid[1]);
            TestAssert.Equal(f5, afterInvalid[2]);

            // 6. Relative path deduplicates against canonical full path.
            using (TempTestDirectory tempDir = new TempTestDirectory("RecentRel"))
            {
                string absFile = tempDir.GetFilePath("relative_case.eddx");
                string prevCwd = Environment.CurrentDirectory;
                try
                {
                    Environment.CurrentDirectory = tempDir.RootPath;
                    store.Record(absFile);
                    store.Record(".\\relative_case.eddx");
                    IReadOnlyList<string> relList = store.Load();
                    TestAssert.Equal(5, relList.Count);
                    TestAssert.Equal(absFile, relList[0], "Relative path must normalize and deduplicate.");
                }
                finally
                {
                    Environment.CurrentDirectory = prevCwd;
                }
            }

            // 7. Remove & Clear.
            store.Remove(f6);
            IReadOnlyList<string> afterRemove = store.Load();
            TestAssert.Equal(4, afterRemove.Count, "Remove must drop matching entry.");
            TestAssert.False(afterRemove.Any(p => string.Equals(p, f6, StringComparison.OrdinalIgnoreCase)));

            store.Clear();
            TestAssert.Equal(0, store.Load().Count, "Clear must empty store.");
        }

        public static void VerifyRegistryRecentFilesBackendPersistenceAndHygiene()
        {
            string testParentKey = @"Software\EddxViewer\Tests";
            string testSubKey = testParentKey + @"\RecentFiles_" + Guid.NewGuid().ToString("N");

            try
            {
                var backend = new RegistryRecentFilesBackend(testSubKey, RecentFilesStore.DefaultMaxCount);
                var store = new RecentFilesStore(backend, RecentFilesStore.DefaultMaxCount, DiagramViewerDispatcher.IsSupportedFile);

                // Missing key returns empty safely.
                TestAssert.Equal(0, store.Load().Count, "Missing registry key must return empty list.");

                string f1 = @"C:\Temp\alpha.eddx";
                string f2 = @"C:\Temp\beta.vsdx";
                string f3 = @"C:\Temp\gamma.eddx";
                string f4 = @"C:\Temp\delta.vsdx";
                string f5 = @"C:\Temp\epsilon.eddx";
                string f6 = @"C:\Temp\zeta.vsdx";

                store.Record(f1);
                store.Record(f2);
                store.Record(f3);
                store.Record(f4);
                store.Record(f5);

                // Verify actual REG_SZ values File1..File5.
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
                {
                    TestAssert.NotNull(key, "Registry key should be created on Record.");
                    for (int slot = 1; slot <= 5; slot++)
                    {
                        TestAssert.Equal(RegistryValueKind.String, key.GetValueKind("File" + slot), $"File{slot} must be REG_SZ.");
                    }
                    TestAssert.Equal(f5, key.GetValue("File1") as string);
                    TestAssert.Equal(f4, key.GetValue("File2") as string);
                    TestAssert.Equal(f3, key.GetValue("File3") as string);
                    TestAssert.Equal(f2, key.GetValue("File4") as string);
                    TestAssert.Equal(f1, key.GetValue("File5") as string);
                }

                // Simulate another .exe writing stale File6, REG_DWORD, and unsupported extension.
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: true))
                {
                    TestAssert.NotNull(key);
                    key.SetValue("File6", @"C:\Temp\stale.eddx", RegistryValueKind.String);
                    key.SetValue("File2", 12345, RegistryValueKind.DWord);
                    key.SetValue("File3", @"C:\Temp\unsupported.vsd", RegistryValueKind.String);
                    key.DeleteValue("File4", throwOnMissingValue: false);
                    key.DeleteValue("File5", throwOnMissingValue: false);
                }

                // Reload via a brand-new instance (cross-instance persistence & sanitization).
                var reloadedStore = new RecentFilesStore(
                    new RegistryRecentFilesBackend(testSubKey, RecentFilesStore.DefaultMaxCount),
                    RecentFilesStore.DefaultMaxCount,
                    DiagramViewerDispatcher.IsSupportedFile);
                IReadOnlyList<string> reloaded = reloadedStore.Load();
                TestAssert.Equal(1, reloaded.Count, "Non-string REG_DWORD, unsupported ext, and File6 must be ignored.");
                TestAssert.Equal(f5, reloaded[0]);

                // Recording a new valid entry cleans up stale File6 and compacts slots.
                reloadedStore.Record(f6);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
                {
                    TestAssert.NotNull(key);
                    TestAssert.Equal(f6, key.GetValue("File1") as string);
                    TestAssert.Equal(f5, key.GetValue("File2") as string);
                    TestAssert.True(key.GetValue("File3") == null, "Stale File3 must be deleted after compaction.");
                    TestAssert.True(key.GetValue("File6") == null, "Stale File6 must be deleted after compaction.");
                }

                // Clear removes File1..File3 without leaving stale entries.
                reloadedStore.Clear();
                TestAssert.Equal(0, reloadedStore.Load().Count);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
                {
                    TestAssert.NotNull(key);
                    TestAssert.True(key.GetValue("File1") == null, "File1 must be deleted on Clear.");
                    TestAssert.True(key.GetValue("File2") == null, "File2 must be deleted on Clear.");
                }
            }
            finally
            {
                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
                    using (RegistryKey parent = Registry.CurrentUser.OpenSubKey(testParentKey, writable: false))
                    {
                        if (parent != null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                        {
                            Registry.CurrentUser.DeleteSubKey(testParentKey, throwOnMissingSubKey: false);
                        }
                    }
                }
                catch
                {
                }
            }
        }
    }
}
