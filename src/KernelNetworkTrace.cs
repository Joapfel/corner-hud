using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;

namespace CornerHud
{
    internal sealed class KernelNetworkTrace : IDisposable
    {
        private const uint RealTimeMode = 0x100;
        private const uint ProcessRealTimeRecords = 0x10000100;
        private const uint StopSession = 1;
        private const uint FlushSession = 3;
        private const uint AlreadyExists = 183;
        private const ulong InvalidTraceHandle = ulong.MaxValue;
        private static readonly Guid Provider = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        private readonly string name;
        private readonly Guid sessionId = Guid.NewGuid();
        private readonly EventCallback callback;
        private readonly BufferCallback bufferCallback;
        private readonly AutoResetEvent bufferFlushed = new AutoResetEvent(false);
        private readonly object countsLock = new object();
        private Dictionary<int, TransferBytes> counts = new Dictionary<int, TransferBytes>();
        private volatile InternetEndpoints endpoints;
        private int topologySample;
        private ulong sessionHandle;
        private ulong consumerHandle = InvalidTraceHandle;
        private IntPtr loggerName;
        private Thread reader;

        private KernelNetworkTrace(string name)
        {
            this.name = name;
            callback = OnEvent;
            bufferCallback = OnBuffer;
            RefreshEndpoints();
        }

        public static uint Start(string name, out KernelNetworkTrace trace)
        {
            var created = new KernelNetworkTrace(name);
            uint error = created.Open();
            if (error != 0)
            {
                created.Dispose();
                trace = null;
                return error;
            }
            trace = created;
            return 0;
        }

        public bool IsRunning { get { return reader != null && reader.IsAlive; } }

        public Dictionary<int, TransferBytes> TakeCounts()
        {
            if (unchecked((uint)(Environment.TickCount - topologySample)) >= 5000)
                RefreshEndpoints();

            // A quiet connection may leave a partially filled buffer on the ETW side.
            // Flush before taking a one-second snapshot and allow the consumer to catch up.
            bufferFlushed.Reset();
            IntPtr properties = AllocateProperties();
            try
            {
                if (ControlTrace(sessionHandle, null, properties, FlushSession) == 0)
                    bufferFlushed.WaitOne(100);
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }

            lock (countsLock)
            {
                Dictionary<int, TransferBytes> snapshot = counts;
                counts = new Dictionary<int, TransferBytes>();
                return snapshot;
            }
        }

        private uint Open()
        {
            IntPtr properties = AllocateProperties();
            try
            {
                ulong handle;
                uint error = StartTrace(out handle, name, properties);
                if (error == AlreadyExists && ControlTrace(0, name, properties, StopSession) == 0)
                {
                    WriteProperties(properties);
                    error = StartTrace(out handle, name, properties);
                }
                if (error != 0)
                    return error;
                sessionHandle = handle;
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }

            Guid provider = Provider;
            // Informational events for IPv4 and IPv6 on Microsoft-Windows-Kernel-Network.
            uint enabled = EnableTraceEx2(sessionHandle, ref provider, 1, 4, 0x30, 0, 0, IntPtr.Zero);
            if (enabled != 0)
                return enabled;

            loggerName = Marshal.StringToHGlobalUni(name);
            var logfile = new TraceLogfile
            {
                LoggerName = loggerName,
                ProcessTraceMode = ProcessRealTimeRecords,
                BufferCallback = Marshal.GetFunctionPointerForDelegate(bufferCallback),
                Callback = Marshal.GetFunctionPointerForDelegate(callback)
            };
            consumerHandle = OpenTrace(ref logfile);
            if (consumerHandle == InvalidTraceHandle)
            {
                int error = Marshal.GetLastWin32Error();
                return error != 0 ? (uint)error : 1;
            }

            ulong consumer = consumerHandle;
            reader = new Thread(delegate()
            {
                try { ProcessTrace(ref consumer, 1, IntPtr.Zero, IntPtr.Zero); }
                finally
                {
                    FreeLoggerName();
                    GC.KeepAlive(callback);
                    GC.KeepAlive(bufferCallback);
                }
            }) { IsBackground = true, Name = "Corner HUD network trace" };
            reader.Start();
            return 0;
        }

        private uint OnBuffer(IntPtr logfile)
        {
            bufferFlushed.Set();
            return 1;
        }

        private void OnEvent(ref TraceRecord record)
        {
            if (record.Provider != Provider || record.Version != 0 || record.Data == IntPtr.Zero)
                return;

            bool upload;
            switch (record.EventId)
            {
                case 10: case 26: case 42: case 58: upload = true; break;
                case 11: case 27: case 43: case 59: upload = false; break;
                default: return;
            }

            bool ipv6 = record.EventId == 26 || record.EventId == 27 || record.EventId == 58 || record.EventId == 59;
            int addressSize = ipv6 ? 16 : 4;
            // All eight v0 templates begin with PID, byte count, destination address, and source address.
            if (record.Length < 8 + 2 * addressSize ||
                IsLoopback(record.Data, 8, ipv6) || IsLoopback(record.Data, 8 + addressSize, ipv6))
                return;

            int pid = Marshal.ReadInt32(record.Data);
            uint bytes = unchecked((uint)Marshal.ReadInt32(record.Data, 4));
            if (pid < 0 || bytes == 0)
                return;

            InternetEndpoints current = endpoints;
            bool internet = current != null &&
                (current.IsPublicOffLink(record.Data, 8, ipv6) ||
                 current.IsPublicOffLink(record.Data, 8 + addressSize, ipv6));

            lock (countsLock)
            {
                TransferBytes transfer;
                counts.TryGetValue(pid, out transfer);
                if (upload)
                    transfer.Up += bytes;
                else
                    transfer.Down += bytes;
                if (internet)
                    transfer.Internet += bytes;
                counts[pid] = transfer;
            }
        }

        private void RefreshEndpoints()
        {
            topologySample = Environment.TickCount;
            try { endpoints = InternetEndpoints.ReadLocal(); }
            catch (NetworkInformationException) { }
        }

        private static bool IsLoopback(IntPtr data, int offset, bool ipv6)
        {
            if (!ipv6)
                return Marshal.ReadByte(data, offset) == 127;

            return Marshal.ReadInt64(data, offset) == 0 &&
                (Marshal.ReadInt64(data, offset + 8) == 0x0100000000000000L ||
                 (Marshal.ReadInt32(data, offset + 8) == unchecked((int)0xffff0000) &&
                  Marshal.ReadByte(data, offset + 12) == 127));
        }

        private IntPtr AllocateProperties()
        {
            var memory = Marshal.AllocHGlobal(120 + (name.Length + 1) * 2);
            WriteProperties(memory);
            return memory;
        }

        private void WriteProperties(IntPtr memory)
        {
            var properties = new TraceProperties
            {
                Size = (uint)(120 + (name.Length + 1) * 2),
                Guid = sessionId,
                Clock = 1,
                Flags = 0x20000,
                BufferSizeKb = 64,
                MinimumBuffers = 16,
                MaximumBuffers = 64,
                Mode = RealTimeMode,
                FlushSeconds = 1,
                LoggerNameOffset = 120
            };
            Marshal.StructureToPtr(properties, memory, false);
            // Reserve and terminate the trailing UTF-16 name buffer used by the controller.
            for (int i = 0; i <= name.Length; i++)
                Marshal.WriteInt16(memory, 120 + 2 * i, i == name.Length ? (short)0 : (short)name[i]);
        }

        public void Dispose()
        {
            if (sessionHandle != 0)
            {
                IntPtr properties = AllocateProperties();
                try { ControlTrace(sessionHandle, null, properties, StopSession); }
                finally { Marshal.FreeHGlobal(properties); }
                sessionHandle = 0;
            }
            if (consumerHandle != InvalidTraceHandle)
            {
                CloseTrace(consumerHandle);
                consumerHandle = InvalidTraceHandle;
            }
            if (reader == null)
            {
                FreeLoggerName();
                bufferFlushed.Dispose();
            }
            else if (reader.Join(1000))
            {
                reader = null;
                bufferFlushed.Dispose();
            }
        }

        private void FreeLoggerName()
        {
            if (loggerName != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(loggerName);
                loggerName = IntPtr.Zero;
            }
        }

        internal struct TransferBytes
        {
            public ulong Down;
            public ulong Up;
            public ulong Internet;
        }

        // These native layouts are for the x64 executable built by build.ps1.
        [StructLayout(LayoutKind.Explicit, Size = 120)]
        private struct TraceProperties
        {
            [FieldOffset(0)] public uint Size;             // Wnode.BufferSize
            [FieldOffset(24)] public Guid Guid;            // Wnode.Guid
            [FieldOffset(40)] public uint Clock;           // Wnode.ClientContext
            [FieldOffset(44)] public uint Flags;           // Wnode.Flags
            [FieldOffset(48)] public uint BufferSizeKb;
            [FieldOffset(52)] public uint MinimumBuffers;
            [FieldOffset(56)] public uint MaximumBuffers;
            [FieldOffset(64)] public uint Mode;
            [FieldOffset(68)] public uint FlushSeconds;
            [FieldOffset(116)] public uint LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Explicit, Size = 448)]
        private struct TraceLogfile
        {
            [FieldOffset(8)] public IntPtr LoggerName;
            [FieldOffset(28)] public uint ProcessTraceMode;
            [FieldOffset(400)] public IntPtr BufferCallback;
            [FieldOffset(424)] public IntPtr Callback;    // EventRecordCallback union member
        }

        [StructLayout(LayoutKind.Explicit, Size = 112)]
        private struct TraceRecord
        {
            [FieldOffset(24)] public Guid Provider;        // EventHeader.ProviderId
            [FieldOffset(40)] public ushort EventId;       // EventHeader.EventDescriptor.Id
            [FieldOffset(42)] public byte Version;
            [FieldOffset(86)] public ushort Length;        // UserDataLength
            [FieldOffset(96)] public IntPtr Data;          // UserData
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void EventCallback(ref TraceRecord record);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint BufferCallback(IntPtr logfile);

        [DllImport("advapi32.dll", EntryPoint = "StartTraceW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint StartTrace(out ulong handle, string name, IntPtr properties);

        [DllImport("advapi32.dll", EntryPoint = "ControlTraceW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint ControlTrace(ulong handle, string name, IntPtr properties, uint code);

        [DllImport("advapi32.dll")]
        private static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint controlCode, byte level,
            ulong anyKeywords, ulong allKeywords, uint timeout, IntPtr parameters);

        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern ulong OpenTrace(ref TraceLogfile logfile);

        [DllImport("advapi32.dll")]
        private static extern uint ProcessTrace(ref ulong handle, uint count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        private static extern uint CloseTrace(ulong handle);
    }
}
