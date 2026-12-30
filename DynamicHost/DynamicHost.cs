using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace DynamicHost
{
    internal class DynamicHost
    {
        private const byte DISCOVER = 1;
        private const byte OFFER = 2;
        private const byte REQUEST = 3;
        private const byte ACK = 5;
        private const byte RELEASE = 7;

        private const int HEADER_SIZE = 240;

        private static string serverIP = "127.0.0.2";
        private static int serverPort = 67;

        private static string currentIP = "0.0.0.0";
        private static int leaseTime = 3600;

        private static byte[] macBytes;
        private static uint transactionID;

        private static UdpClient client;

        static void Main(string[] args)
        {
            if (args.Length > 0)
            {
                string[] parts = args[0].Replace('-', ':').Split(':');
                macBytes = new byte[6];
                if (parts.Length != 6)
                {
                    Console.WriteLine("Invalid MAC address.");
                    return;
                }
                for (int i = 0; i < 6; i++)
                {
                    if (parts[i].Length != 2 || !byte.TryParse(parts[i],
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out macBytes[i]))
                    {
                        Console.WriteLine("Invalid MAC address.");
                        return;
                    }
                }
            }
            else
                macBytes = GenerateMac();

            if (args.Length > 1)
            {
                IPAddress address;
                if (!IPAddress.TryParse(args[1], out address) ||
                    address.AddressFamily != AddressFamily.InterNetwork)
                {
                    Console.WriteLine("Invalid server IP.");
                    return;
                }
                serverIP = address.ToString();
            }

            Console.WriteLine(
                "DynamicHost starting. MAC=" +
                FormatMac(macBytes));

            Console.WriteLine("IP=" + currentIP);

            Console.WriteLine(
                "DHCP Server=" + serverIP +
                ":" + serverPort);

            Console.WriteLine();

            while (true)
            {
                Console.Write("> ");

                string command = Console.ReadLine();

                if (command == null)
                    break;

                command = command.Trim();
                if (command.StartsWith("echo ", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(command.Substring(5));
                    continue;
                }
                command = command.ToLowerInvariant();

                if (command == "dhcp")
                {
                    GetIP();
                }
                else if (command == "dhcp renew")
                {
                    RenewIP();
                }
                else if (command == "dhcp release")
                {
                    ReleaseIP();
                }
                else if (command == "show ip")
                {
                    Console.WriteLine(currentIP);
                }
                else if (command == "exit" || command == "quit")
                {
                    ReleaseIP();
                    if (client != null) client.Close();
                    break;
                }
                else if (command != "")
                {
                    Console.WriteLine("Unknown command.");
                }
            }
        }

        private static void GetIP()
        {
            try
            {
                Console.WriteLine(
                    "Sending DHCP DISCOVER...");

                byte[] discover =
                    CreatePacket(DISCOVER, null, false);

                SendPacket(discover);

                byte[] offer = ReceivePacket();

                if (GetMessageType(offer) != OFFER)
                {
                    Console.WriteLine(
                        "Invalid DHCP OFFER.");

                    return;
                }

                string offeredIP = ReadAssignedIP(offer);

                Console.WriteLine(
                    "DHCPOFFER received: " + offeredIP);

                Console.WriteLine(
                    "Sending DHCP REQUEST...");

                byte[] request =
                    CreatePacket(REQUEST, offeredIP, false);

                SendPacket(request);

                byte[] ack = ReceivePacket();

                if (GetMessageType(ack) != ACK)
                {
                    Console.WriteLine(
                        "DHCP ACK not received.");

                    return;
                }

                currentIP = ReadAssignedIP(ack);
                leaseTime = ReadLeaseTime(ack);

                Console.WriteLine("DHCPACK received.");

                Console.WriteLine(
                    "Assigned IP: " + currentIP);

                Console.WriteLine(
                    "Mask: " + ReadOptionIP(ack, 1));

                Console.WriteLine(
                    "GW: " + ReadOptionIP(ack, 3));

                Console.WriteLine(
                    "Lease Time: " +
                    leaseTime + " seconds");
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    "DHCP Error: " + ex.Message);
            }
        }

        private static void RenewIP()
        {
            if (currentIP == "0.0.0.0")
            {
                Console.WriteLine(
                    "No IP address to renew.");

                return;
            }

            try
            {
                Console.WriteLine(
                    "Sending DHCP RENEW...");

                byte[] request =
                    CreatePacket(REQUEST, null, true);

                SendPacket(request);

                byte[] ack = ReceivePacket();

                if (GetMessageType(ack) != ACK)
                    throw new Exception("DHCP ACK not received.");

                currentIP = ReadAssignedIP(ack);
                leaseTime = ReadLeaseTime(ack);

                Console.WriteLine(
                    "IP renewed: " + currentIP);

                Console.WriteLine(
                    "Lease Time: " +
                    leaseTime + " seconds");
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    "Renew Error: " + ex.Message);
            }
        }

        private static void ReleaseIP()
        {
            if (currentIP == "0.0.0.0")
                return;

            try
            {
                Console.WriteLine(
                    "Sending DHCP RELEASE...");

                byte[] release =
                    CreatePacket(RELEASE, null, true);

                SendPacket(release);

                Console.WriteLine(
                    "Released IP: " + currentIP);

                currentIP = "0.0.0.0";
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    "Release Error: " + ex.Message);
            }
        }

        private static byte[] CreatePacket(
            byte messageType,
            string requestedIP,
            bool renewal)
        {
            List<byte> options = new List<byte>();

            options.Add(53);
            options.Add(1);
            options.Add(messageType);

            if (messageType == REQUEST && !renewal)
            {
                options.Add(50);
                options.Add(4);

                options.AddRange(
                    IPAddress.Parse(requestedIP)
                    .GetAddressBytes());

                options.Add(54);
                options.Add(4);

                options.AddRange(
                    IPAddress.Parse(serverIP)
                    .GetAddressBytes());
            }

            options.Add(255);

            byte[] packet =
                new byte[HEADER_SIZE + options.Count];

            packet[0] = 1;
            packet[1] = 1;
            packet[2] = 6;
            packet[3] = 0;

            if (messageType != REQUEST || renewal)
                transactionID = (uint)Guid.NewGuid().GetHashCode();

            byte[] xid =
                BitConverter.GetBytes(transactionID);

            if (BitConverter.IsLittleEndian)
                Array.Reverse(xid);

            Buffer.BlockCopy(
                xid, 0, packet, 4, 4);

            if (renewal &&
                currentIP != "0.0.0.0")
            {
                byte[] address =
                    IPAddress.Parse(currentIP)
                    .GetAddressBytes();

                Buffer.BlockCopy(
                    address, 0, packet, 12, 4);
            }

            Buffer.BlockCopy(
                macBytes, 0,
                packet, 28, 6);

            packet[236] = 99;
            packet[237] = 130;
            packet[238] = 83;
            packet[239] = 99;

            Buffer.BlockCopy(
                options.ToArray(),
                0,
                packet,
                HEADER_SIZE,
                options.Count);

            return packet;
        }

        private static void SendPacket(byte[] packet)
        {
            if (client != null)
                client.Close();

            client = new UdpClient(
                new IPEndPoint(
                    IPAddress.Loopback, 0));

            client.Client.ReceiveTimeout = 5000;

            client.Send(
                packet,
                packet.Length,
                new IPEndPoint(
                    IPAddress.Parse(serverIP),
                    serverPort));
        }

        private static byte[] ReceivePacket()
        {
            IPEndPoint remote =
                new IPEndPoint(IPAddress.Any, 0);

            return client.Receive(ref remote);
        }

        private static byte GetMessageType(byte[] packet)
        {
            int index = HEADER_SIZE;

            while (index < packet.Length)
            {
                byte option = packet[index++];

                if (option == 255)
                    break;

                if (option == 0)
                    continue;

                int length = packet[index++];

                if (option == 53 && length == 1)
                    return packet[index];

                index += length;
            }

            return 0;
        }

        private static string ReadAssignedIP(byte[] packet)
        {
            return new IPAddress(
                new byte[]
                {
                    packet[16],
                    packet[17],
                    packet[18],
                    packet[19]
                }).ToString();
        }

        private static int ReadLeaseTime(byte[] packet)
        {
            int index = HEADER_SIZE;

            while (index < packet.Length)
            {
                byte option = packet[index++];

                if (option == 255)
                    break;

                if (option == 0)
                    continue;

                int length = packet[index++];

                if (option == 51 && length == 4)
                {
                    return
                        (packet[index] << 24) |
                        (packet[index + 1] << 16) |
                        (packet[index + 2] << 8) |
                        packet[index + 3];
                }

                index += length;
            }

            return 3600;
        }

        private static string ReadOptionIP(
            byte[] packet,
            byte optionCode)
        {
            int index = HEADER_SIZE;

            while (index < packet.Length)
            {
                byte option = packet[index++];

                if (option == 255)
                    break;

                if (option == 0)
                    continue;

                int length = packet[index++];

                if (option == optionCode && length == 4)
                {
                    return new IPAddress(
                        new byte[]
                        {
                            packet[index],
                            packet[index + 1],
                            packet[index + 2],
                            packet[index + 3]
                        }).ToString();
                }

                index += length;
            }

            return "0.0.0.0";
        }

        private static byte[] GenerateMac()
        {
            byte[] mac = new byte[6];

            Random random = new Random();

            random.NextBytes(mac);

            mac[0] = (byte)((mac[0] | 2) & 254);

            return mac;
        }

        private static string FormatMac(byte[] mac)
        {
            return BitConverter.ToString(mac)
                .Replace("-", ":");
        }
    }
}