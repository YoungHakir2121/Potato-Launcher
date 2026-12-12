using System;
using System.Management;
using System.Text;

namespace PotatoLauncher.Services
{
    public static class HardwareDiagnosticsService
    {
        public static string GetSummary()
        {
            string cpu = "CPU: не определён";
            string gpu = "GPU: не определён";
            string ram = "ОЗУ: не определено";
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                    foreach (ManagementObject item in searcher.Get())
                    { cpu = Convert.ToString(item["Name"]); break; }
            }
            catch { }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (ManagementObject item in searcher.Get())
                    { gpu = Convert.ToString(item["Name"]); break; }
            }
            catch { }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                    foreach (ManagementObject item in searcher.Get())
                    {
                        ulong bytes = Convert.ToUInt64(item["TotalPhysicalMemory"]);
                        ram = (bytes / 1024 / 1024 / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ГБ RAM";
                        break;
                    }
            }
            catch { }
            return cpu + " • " + gpu + " • " + ram + " • " + Environment.OSVersion.VersionString;
        }

        public static string GetReport()
        {
            var report = new StringBuilder();
            report.AppendLine("Диагностика Potato Launcher");
            report.AppendLine("ОС: " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)"));
            report.AppendLine("Процесс лаунчера: " + (Environment.Is64BitProcess ? "64-bit" : "32-bit"));
            report.AppendLine(".NET: " + Environment.Version);
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores FROM Win32_Processor"))
                    foreach (ManagementObject item in searcher.Get())
                        report.AppendLine("CPU: " + Convert.ToString(item["Name"]) + "; ядер: " + Convert.ToString(item["NumberOfCores"]));
            }
            catch (Exception ex) { report.AppendLine("CPU: WMI недоступен (" + ex.Message + ")"); }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM, DriverVersion FROM Win32_VideoController"))
                    foreach (ManagementObject item in searcher.Get())
                    {
                        ulong bytes = 0;
                        try { bytes = Convert.ToUInt64(item["AdapterRAM"]); } catch { }
                        report.AppendLine("GPU: " + Convert.ToString(item["Name"]));
                        if (bytes > 0) report.AppendLine("Видеопамять (отчёт драйвера): " + (bytes / 1024 / 1024) + " МБ");
                        report.AppendLine("Драйвер GPU: " + Convert.ToString(item["DriverVersion"]));
                    }
            }
            catch (Exception ex) { report.AppendLine("GPU: WMI недоступен (" + ex.Message + ")"); }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                    foreach (ManagementObject item in searcher.Get())
                    {
                        ulong bytes = Convert.ToUInt64(item["TotalPhysicalMemory"]);
                        report.AppendLine("ОЗУ: " + (bytes / 1024 / 1024) + " МБ");
                    }
            }
            catch (Exception ex) { report.AppendLine("ОЗУ: WMI недоступен (" + ex.Message + ")"); }
            report.AppendLine();
            report.AppendLine("Примечание: AdapterRAM у некоторых Intel iGPU может быть нулевым или неточным; это не объём выделяемой системной памяти.");
            report.AppendLine("Отчёт не проверяет фактическую поддержку OpenGL — её нужно сверять с драйвером и логом игры.");
            return report.ToString();
        }
    }
}
