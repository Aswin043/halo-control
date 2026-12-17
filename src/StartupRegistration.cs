using System;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;

namespace Halo
{
    static class StartupRegistration
    {
        const string Name = "Halo Control";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string Executable = Assembly.GetExecutingAssembly().Location;
        static readonly string Command = "\"" + Executable + "\" --collapsed";

        public static string Mode()
        {
            try
            {
                dynamic task = TaskFolder().GetTask(Name);
                if (task.Enabled && String.Equals((string)task.Definition.Actions.Item(1).Path, Executable,
                    StringComparison.OrdinalIgnoreCase)) return "Task Scheduler";
            }
            catch (Exception) { }
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                return key != null && String.Equals(key.GetValue(Name) as string, Command,
                    StringComparison.OrdinalIgnoreCase) ? "Windows Startup" : "Off";
            }
        }

        public static string Configure(bool enabled)
        {
            try
            {
                dynamic service = Connect();
                dynamic folder = service.GetFolder(@"\");
                if (enabled)
                {
                    string user = WindowsIdentity.GetCurrent().User.Value;
                    dynamic task = service.NewTask(0);
                    task.RegistrationInfo.Description = "Displays the Halo control widget in the signed-in desktop session.";
                    task.Principal.UserId = user;
                    task.Principal.LogonType = 3;
                    task.Principal.RunLevel = 0;
                    task.Settings.Enabled = true;
                    task.Settings.DisallowStartIfOnBatteries = false;
                    task.Settings.StopIfGoingOnBatteries = false;
                    task.Settings.StartWhenAvailable = true;
                    task.Settings.ExecutionTimeLimit = "PT0S";
                    task.Settings.RestartInterval = "PT1M";
                    task.Settings.RestartCount = 3;
                    task.Settings.MultipleInstances = 2;
                    dynamic logon = task.Triggers.Create(9);
                    logon.UserId = user;
                    dynamic unlock = task.Triggers.Create(11);
                    unlock.UserId = user;
                    unlock.StateChange = 8;
                    dynamic action = task.Actions.Create(0);
                    action.Path = Executable;
                    action.Arguments = "--collapsed";
                    action.WorkingDirectory = Path.GetDirectoryName(Executable);
                    folder.RegisterTaskDefinition(Name, task, 6, user, null, 3, null);
                }
                else
                {
                    try { folder.GetTask(Name).Enabled = false; }
                    catch (System.Runtime.InteropServices.COMException error)
                    {
                        if (error.ErrorCode != unchecked((int)0x80070002)) throw;
                    }
                }
                SetRun(false);
                return enabled ? "Task Scheduler" : "Off";
            }
            catch (Exception)
            {
                SetRun(enabled);
                return Mode();
            }
        }

        static void SetRun(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(Name, Command, RegistryValueKind.String);
                else key.DeleteValue(Name, false);
            }
        }

        static dynamic TaskFolder() { return Connect().GetFolder(@"\"); }

        static dynamic Connect()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service;
        }
    }
}
