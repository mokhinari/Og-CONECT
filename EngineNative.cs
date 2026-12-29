using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace OgConect
{
    internal sealed class CoreSession : IDisposable
    {
        // Xray-core v26.12.22 compatibility executables verified during packaging.
        private const string Core64Sha256 = "AE822A90C80378365C4656B6606B3F226D36AA7CD4C1255C37FB8F031FCAB3EB";
        private const string Core32Sha256 = "479DC9553540CFDE2F22484CE84C47B21681D746DD8DD4E9EE48571C9BEA879C";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly SafeFileHandle job;
        private readonly FileStream verifiedBinary;
        private bool launched;

        internal Process Process { get; private set; }
        internal int Port { get; private set; }
        internal bool Started { get; private set; }
        internal UserProxy Gateway { get; private set; }

        private readonly bool clock;
        internal CoreSession(string path, int port, bool internalClock=false)
        {
            Port = port;
            clock=internalClock;
            verifiedBinary = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                Verify();
                job = NativeCore.CreateKillJob();
            }
            catch
            {
                verifiedBinary.Dispose();
                throw;
            }
        }

        private void Verify()
        {
            string expected = clock?TunAdapter.Pin:Environment.Is64BitOperatingSystem ? Core64Sha256 : Core32Sha256;
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(verifiedBinary)).Replace("-", "");
                if (!String.Equals(actual, expected, StringComparison.Ordinal))
                    throw new InvalidOperationException("The bundled proxy core did not pass verification.");
            }
        }

        internal void Start(string path, string config)
        {
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var settings = new ProcessStartInfo
            {
                FileName = path,
                Arguments = clock?"run -c stdin":"run -format json -c stdin:",
                WorkingDirectory = system,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            settings.EnvironmentVariables.Clear();
            settings.EnvironmentVariables["SystemRoot"] = windows;
            settings.EnvironmentVariables["windir"] = windows;
            settings.EnvironmentVariables["PATH"] = system;

            Process = new Process { StartInfo = settings };
            if (!Process.Start())
                throw new InvalidOperationException("The proxy core did not start.");
            launched = true;
            NativeCore.Attach(job, Process.Handle);

            Process.BeginOutputReadLine();
            Process.BeginErrorReadLine();
            byte[] data = Utf8.GetBytes(config);
            try
            {
                using (Stream input = Process.StandardInput.BaseStream)
                {
                    input.Write(data, 0, data.Length);
                }
                Started = true;
            }
            finally
            {
                Array.Clear(data, 0, data.Length);
            }
        }

        internal void OpenGateway(string password)
        {
            Gateway = new UserProxy(Process.Id, Port, password);
        }

        internal void TakeOverGateway(CoreSession previous)
        {
            var temporary = Gateway;
            previous.Gateway.RouteTo(temporary);
            Gateway = previous.Gateway;
            previous.Gateway = temporary;
        }

        public void Dispose()
        {
            if (Gateway != null) Gateway.Dispose();
            job.Dispose();
            try
            {
                if (launched && !Process.HasExited)
                {
                    try
                    {
                        Process.Kill();
                    }
                    catch (Win32Exception)
                    {
                        // Process exit can race the stop after the job handle is closed.
                    }
                    catch (InvalidOperationException)
                    {
                        // Windows has already ended the process.
                    }
                    Process.WaitForExit(1000);
                }
            }
            finally
            {
                if (Process != null)
                    Process.Dispose();
                verifiedBinary.Dispose();
            }
        }
    }

    internal static class NativeCore
    {
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;
        private const int JobObjectExtendedLimitInformation = 9;
        private const int TcpTableOwnerPidListener = 3;
        private const uint ErrorInsufficientBuffer = 122;

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimitInformation
        {
            internal long PerProcessUserTimeLimit;
            internal long PerJobUserTimeLimit;
            internal uint LimitFlags;
            internal UIntPtr MinimumWorkingSetSize;
            internal UIntPtr MaximumWorkingSetSize;
            internal uint ActiveProcessLimit;
            internal UIntPtr Affinity;
            internal uint PriorityClass;
            internal uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            internal ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimitInformation
        {
            internal BasicLimitInformation BasicLimitInformation;
            internal IoCounters IoInfo;
            internal UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr securityAttributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass,
            ref ExtendedLimitInformation information, uint informationLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size,
            [MarshalAs(UnmanagedType.Bool)] bool sorted, int addressFamily, int tableClass, uint reserved);

        internal static SafeFileHandle CreateKillJob()
        {
            SafeFileHandle job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                job.Dispose();
                throw new Win32Exception(error);
            }

            var information = new ExtendedLimitInformation();
            information.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref information,
                    (uint)Marshal.SizeOf(typeof(ExtendedLimitInformation))))
            {
                int error = Marshal.GetLastWin32Error();
                job.Dispose();
                throw new Win32Exception(error);
            }
            return job;
        }

        internal static void Attach(SafeFileHandle job, IntPtr process)
        {
            if (!AssignProcessToJobObject(job, process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        internal static bool OwnsLoopbackListener(int processId, int port)
        {
            return FindOwner(port, 0) == processId;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle token);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);

        internal static bool IsLocalUser(int sourcePort, int listenerPort)
        {
            int pid = FindOwner(sourcePort, listenerPort);
            if (pid <= 0) return false;
            using (var handle = OpenProcess(0x1000, false, pid))
            {
                SafeFileHandle token;
                if (handle.IsInvalid || !OpenProcessToken(handle.DangerousGetHandle(), 8, out token)) return false;
                using (token)
                using (var client = new WindowsIdentity(token.DangerousGetHandle()))
                using (var current = WindowsIdentity.GetCurrent())
                    return current.User != null && current.User.Equals(client.User);
            }
        }

        private static int FindOwner(int port, int remotePort)
        {
            int length = 0;
            int family = (int)AddressFamily.InterNetwork;
            const int ownerPidConnections = 4;
            int table = remotePort == 0 ? TcpTableOwnerPidListener : ownerPidConnections;
            uint error = GetExtendedTcpTable(IntPtr.Zero, ref length, false, family, table, 0);
            if (error != ErrorInsufficientBuffer || length < 4 || length > 4 * 1024 * 1024)
                return -1;

            // Leave space for fresh connections between the sizing and data calls.
            int capacity = length + 24 * 64;
            length = capacity;
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                error = GetExtendedTcpTable(buffer, ref length, false, family, table, 0);
                if (error != 0)
                    return -1;
                int rows = Math.Min(Marshal.ReadInt32(buffer), (capacity - 4) / 24);
                for (int index = 0; index < rows; index++)
                {
                    int row = 4 + index * 24;
                    if (Marshal.ReadInt32(buffer, row + 4) != 0x0100007F)
                        continue;
                    if (remotePort != 0 && (Marshal.ReadInt32(buffer, row) != 5 ||
                        Marshal.ReadInt32(buffer, row + 12) != 0x0100007F ||
                        Marshal.ReadByte(buffer, row + 16) * 256 + Marshal.ReadByte(buffer, row + 17) != remotePort))
                        continue;
                    int localPort = Marshal.ReadByte(buffer, row + 8) * 256 + Marshal.ReadByte(buffer, row + 9);
                    if (localPort == port)
                        return Marshal.ReadInt32(buffer, row + 20);
                }
                return -1;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
