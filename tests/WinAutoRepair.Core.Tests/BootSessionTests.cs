using System;
using System.IO;
using Microsoft.Win32;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    public sealed class BootSessionTests : IDisposable
    {
        private readonly string _path = @"Software\WinAutoRepair-Tests-" + Guid.NewGuid().ToString("N");

        public void Dispose()
        {
            if (WindowsSystemInspector.IsWindows) Registry.CurrentUser.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);
        }

        [WindowsFact]
        public void The_Id_Stays_The_Same_Until_Windows_Drops_The_Key()
        {
            string id = BootSession.GetId(Registry.CurrentUser, _path);
            Assert.NotEqual("", id);
            Assert.Equal(id, BootSession.GetId(Registry.CurrentUser, _path));

            Registry.CurrentUser.DeleteSubKeyTree(_path); // what a restart does to a volatile key
            Assert.NotEqual(id, BootSession.GetId(Registry.CurrentUser, _path));
        }

        [WindowsFact]
        public void Windows_Drops_The_Key_At_A_Restart()
        {
            BootSession.GetId(Registry.CurrentUser, _path);
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_path, writable: true))
                Assert.Throws<IOException>(() => key.CreateSubKey("permanent")); // only a volatile key refuses this
        }

        [WindowsFact]
        public void A_Key_That_Cannot_Be_Written_Gives_No_Id()
        {
            using (RegistryKey parent = Registry.CurrentUser.CreateSubKey(_path))
            using (RegistryKey readOnly = Registry.CurrentUser.OpenSubKey(_path, writable: false))
                Assert.Null(BootSession.GetId(readOnly, "Session"));
        }
    }
}
