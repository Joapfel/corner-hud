using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CornerHud
{
    internal sealed class InternetEndpoints
    {
        private readonly Prefix[] localV4;
        private readonly Prefix[] localV6;

        private InternetEndpoints(Prefix[] v4, Prefix[] v6)
        {
            localV4 = v4;
            localV6 = v6;
        }

        public static InternetEndpoints ReadLocal()
        {
            var v4 = new List<Prefix>();
            var v6 = new List<Prefix>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                try
                {
                    foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                    {
                        IPAddress ip = address.Address;
                        int bits = address.PrefixLength;
                        if (ip.IsIPv4MappedToIPv6 && bits >= 96)
                        {
                            ip = ip.MapToIPv4();
                            bits -= 96;
                        }
                        byte[] bytes = ip.GetAddressBytes();
                        if (bits <= 0 || bits > bytes.Length * 8)
                            continue;
                        if (bytes.Length == 4)
                        {
                            uint addressValue = BitConverter.ToUInt32(bytes, 0);
                            if (IsPublicV4(addressValue))
                                v4.Add(new Prefix(addressValue, 0, bits));
                        }
                        else if (bytes.Length == 16 && (bytes[0] & 0xe0) == 0x20)
                            v6.Add(new Prefix(BitConverter.ToUInt64(bytes, 0), BitConverter.ToUInt64(bytes, 8), bits));
                    }
                }
                catch (NetworkInformationException) { }
            }
            return new InternetEndpoints(v4.ToArray(), v6.ToArray());
        }

        public bool IsPublicOffLink(IntPtr data, int offset, bool ipv6)
        {
            if (!ipv6)
                return IsInternetV4(unchecked((uint)Marshal.ReadInt32(data, offset)));

            ulong first = unchecked((ulong)Marshal.ReadInt64(data, offset));
            ulong second = unchecked((ulong)Marshal.ReadInt64(data, offset + 8));
            // IPv4-mapped and well-known NAT64 addresses carry the IPv4 endpoint in their last four bytes.
            if ((first == 0 && (uint)second == 0xffff0000U) ||
                (first == 0x000000009bff6400UL && (uint)second == 0))
                return IsInternetV4((uint)(second >> 32));

            if ((first & 0xe0) != 0x20 || (uint)first == 0xb80d0120U ||
                (first & 0x00f0ffffUL) == 0x0000ff3fUL) // Documentation ranges 2001:db8::/32 and 3fff::/20.
                return false;
            foreach (Prefix prefix in localV6)
                if (prefix.Contains(first, second))
                    return false;
            return true;
        }

        private bool IsInternetV4(uint address)
        {
            if (!IsPublicV4(address))
                return false;
            foreach (Prefix prefix in localV4)
                if (prefix.Contains(address, 0))
                    return false;
            return true;
        }

        private static bool IsPublicV4(uint address)
        {
            int a = (byte)address;
            int b = (byte)(address >> 8);
            int c = (byte)(address >> 16);
            int d = (byte)(address >> 24);
            return a != 0 && a != 10 && a != 127 && a < 224 &&
                !(a == 100 && b >= 64 && b <= 127) &&
                !(a == 169 && b == 254) &&
                !(a == 172 && b >= 16 && b <= 31) &&
                !(a == 192 && (b == 168 || (b == 0 && (c == 2 || (c == 0 && d != 9 && d != 10))))) &&
                !(a == 198 && (b == 18 || b == 19 || (b == 51 && c == 100))) &&
                !(a == 203 && b == 0 && c == 113);
        }

        private struct Prefix
        {
            private readonly ulong firstMask;
            private readonly ulong secondMask;
            private readonly ulong firstNetwork;
            private readonly ulong secondNetwork;

            public Prefix(ulong first, ulong second, int bits)
            {
                firstMask = Mask(Math.Min(bits, 64));
                secondMask = Mask(Math.Max(0, bits - 64));
                firstNetwork = first & firstMask;
                secondNetwork = second & secondMask;
            }

            public bool Contains(ulong first, ulong second)
            {
                return (first & firstMask) == firstNetwork && (second & secondMask) == secondNetwork;
            }

            private static ulong Mask(int bits)
            {
                ulong mask = 0;
                for (int offset = 0; bits > 0; bits -= 8, offset += 8)
                {
                    int used = Math.Min(8, bits);
                    mask |= (ulong)((0xff << (8 - used)) & 0xff) << offset;
                }
                return mask;
            }
        }
    }
}
