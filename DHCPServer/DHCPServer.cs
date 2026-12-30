using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace DHCPServer
{
    internal class DHCPServer
    {
        private const byte DISCOVER = 1;
        private const byte OFFER = 2;
        private const byte REQUEST = 3;
        private const byte ACK = 5;
        private const byte RELEASE = 7;

        private const int HEADER_SIZE = 240;

        private static UdpClient server;
        private static Timer cleanupTimer;
        private static bool running = true;

        private static string serverIP;
        private static int port;
        private static string subnetMask;
        private static string gateway;

        private static uint poolStart;
        private static uint poolEnd;

        private static int leaseTime;
        private static int offerTime = 30;

        private static readonly object lockObject =
            new object();

        private static Dictionary<string, LeaseInfo> leases =
            new Dictionary<string, LeaseInfo>();

        private static Dictionary<string, OfferInfo> offers =
            new Dictionary<string, OfferInfo>();

        private class LeaseInfo
        {
            public string IP;
            public DateTime Expiration;
        }

        private class OfferInfo
        {
            public string IP;
            public DateTime Expiration;
        }

        static void Main(string[] args)
        {
            try
            {
                LoadSettings();
                if (args.Length > 0)
                {
                    IPAddress address;
                    if (!IPAddress.TryParse(args[0], out address) ||
                        address.AddressFamily != AddressFamily.InterNetwork)
                        throw new Exception("Invalid server IP.");
                    serverIP = address.ToString();
                }

                server = new UdpClient(
                    new IPEndPoint(
                        IPAddress.Parse(serverIP), port));

                cleanupTimer = new Timer(
                    CleanupCallback, null, 1000, 1000);

                Console.WriteLine("DHCP SERVER STARTED");
                Console.WriteLine("IP: " + serverIP);
                Console.WriteLine("Port: " + port);

                Console.WriteLine(
                    "Pool: " +
                    IPToString(poolStart) + " - " +
                    IPToString(poolEnd));

                Console.WriteLine(
                    "Lease Time: " + leaseTime);

                Console.WriteLine(
                    "Offer Time: " + offerTime);

                Thread receiveThread =
                    new Thread(ReceiveMessages);

                receiveThread.IsBackground = true;
                receiveThread.Start();

                Console.WriteLine();
                Console.WriteLine(
                    "Commands: show leases, exit");

                while (running)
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

                    if (command == "show ip")
                    {
                        Console.WriteLine(serverIP);
                    }
                    else if (command == "show leases")
                    {
                        ShowLeases();
                    }
                    else if (command == "exit" ||
                             command == "quit")
                    {
                        running = false;
                        server.Close();
                    }
                    else if (command != "")
                    {
                        Console.WriteLine("Unknown command.");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    "DHCP Server Error: " + ex.Message);
            }
            finally
            {
                running = false;

                if (cleanupTimer != null)
                    cleanupTimer.Dispose();

                if (server != null)
                    server.Close();
            }
        }

        private static void LoadSettings()
        {
            string file = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "DHCPServer.conf");

            Dictionary<string, string> config =
                new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);

            if (File.Exists(file))
            {
                foreach (string line in File.ReadAllLines(file))
                {
                    string text = line.Trim();

                    if (text.Length == 0 ||
                        text.StartsWith("#"))
                        continue;

                    int index = text.IndexOf('=');

                    if (index <= 0)
                        continue;

                    config[text.Substring(0, index).Trim()] =
                        text.Substring(index + 1).Trim();
                }
            }

            serverIP = GetValue(
                config, "ip", "127.0.0.2");

            port = int.Parse(
                GetValue(config, "port", "67"));

            poolStart = IPToNumber(
                GetValue(config, "poolStart", "127.0.0.100"));

            poolEnd = IPToNumber(
                GetValue(config, "poolEnd", "127.0.0.150"));

            leaseTime = int.Parse(
                GetValue(config, "leaseTime", "3600"));

            subnetMask = GetValue(
                config, "subnetMask", "255.255.255.0");

            gateway = GetValue(
                config, "gateway", "127.0.0.1");

            offerTime = int.Parse(
                GetValue(config, "offerTime", "30"));

            if (poolStart > poolEnd)
                throw new Exception("Invalid IP pool.");

            if (leaseTime <= 0 || offerTime <= 0)
                throw new Exception("Invalid time settings.");

            if (port < 1 || port > 65535)
                throw new Exception("Invalid port.");
        }

        private static string GetValue(
            Dictionary<string, string> config,
            string key,
            string defaultValue)
        {
            if (config.ContainsKey(key))
                return config[key];

            return defaultValue;
        }

        private static void ReceiveMessages()
        {
            IPEndPoint remote =
                new IPEndPoint(IPAddress.Any, 0);

            while (running)
            {
                try
                {
                    byte[] packet = server.Receive(ref remote);

                    ProcessPacket(packet, remote);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    if (!running)
                        break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        "Packet Error: " + ex.Message);
                }
            }
        }

        private static void ProcessPacket(
            byte[] packet,
            IPEndPoint remote)
        {
            if (packet.Length < HEADER_SIZE)
                return;

            if (packet[0] != 1 ||
                packet[1] != 1 ||
                packet[2] != 6)
                return;

            if (packet[236] != 99 ||
                packet[237] != 130 ||
                packet[238] != 83 ||
                packet[239] != 99)
                return;

            byte messageType = 0;

            uint requestedIP = 0;
            uint requestedServer = 0;

            bool hasRequestedIP = false;
            bool hasServerID = false;

            uint clientIP = ReadIP(packet, 12);

            int index = HEADER_SIZE;

            while (index < packet.Length)
            {
                byte option = packet[index++];

                if (option == 255)
                    break;

                if (option == 0)
                    continue;

                if (index >= packet.Length)
                    return;

                int length = packet[index++];

                if (index + length > packet.Length)
                    return;

                if (option == 53 && length == 1)
                    messageType = packet[index];

                if (option == 50 && length == 4)
                {
                    requestedIP = ReadIP(packet, index);
                    hasRequestedIP = true;
                }

                if (option == 54 && length == 4)
                {
                    requestedServer = ReadIP(packet, index);
                    hasServerID = true;
                }

                index += length;
            }

            string mac = GetMacAddress(packet);

            if (mac == "")
                return;

            lock (lockObject)
            {
                RemoveExpiredLeases();
                RemoveExpiredOffers();

                if (messageType == DISCOVER)
                {
                    HandleDiscover(mac, packet, remote);
                }
                else if (messageType == REQUEST)
                {
                    HandleRequest(
                        mac,
                        packet,
                        remote,
                        requestedIP,
                        hasRequestedIP,
                        requestedServer,
                        hasServerID,
                        clientIP);
                }
                else if (messageType == RELEASE)
                {
                    HandleRelease(mac, clientIP);
                }
            }
        }

        private static void HandleDiscover(
            string mac,
            byte[] packet,
            IPEndPoint remote)
        {
            string ip = "";

            if (leases.ContainsKey(mac))
            {
                ip = leases[mac].IP;
            }
            else if (offers.ContainsKey(mac))
            {
                ip = offers[mac].IP;
            }
            else
            {
                ip = FindAvailableIP();
            }

            if (ip == "")
            {
                Console.WriteLine(
                    "No available IP for " + mac);

                return;
            }

            if (!leases.ContainsKey(mac))
            {
                offers[mac] = new OfferInfo
                {
                    IP = ip,
                    Expiration =
                        DateTime.UtcNow.AddSeconds(offerTime)
                };
            }

            SendResponse(
                packet, remote, OFFER, ip);

            Console.WriteLine(
                "DHCPDISCOVER: " + mac +
                " -> DHCPOFFER: " + ip);
        }

        private static void HandleRequest(
            string mac,
            byte[] packet,
            IPEndPoint remote,
            uint requestedIP,
            bool hasRequestedIP,
            uint requestedServer,
            bool hasServerID,
            uint clientIP)
        {
            if (hasServerID &&
                requestedServer != IPToNumber(serverIP))
                return;

            string ip = "";

            bool renewal = false;

            if (hasRequestedIP)
            {
                ip = IPToString(requestedIP);
            }
            else if (clientIP != 0)
            {
                ip = IPToString(clientIP);
                renewal = true;
            }
            else if (leases.ContainsKey(mac))
            {
                ip = leases[mac].IP;
                renewal = true;
            }

            if (ip == "")
                return;

            uint number = IPToNumber(ip);

            if (number < poolStart || number > poolEnd)
                return;

            bool alreadyLeased = false;

            if (leases.ContainsKey(mac) &&
                leases[mac].IP == ip)
                alreadyLeased = true;

            if (renewal && !alreadyLeased)
                return;

            if (!renewal && !alreadyLeased)
            {
                if (!offers.ContainsKey(mac))
                    return;

                if (offers[mac].IP != ip)
                    return;

                if (offers[mac].Expiration <= DateTime.UtcNow)
                    return;
            }

            foreach (KeyValuePair<string, LeaseInfo> item
                in leases)
            {
                if (item.Key != mac &&
                    item.Value.IP == ip)
                {
                    Console.WriteLine(
                        "IP conflict: " + ip);

                    return;
                }
            }

            leases[mac] = new LeaseInfo
            {
                IP = ip,
                Expiration =
                    DateTime.UtcNow.AddSeconds(leaseTime)
            };

            if (offers.ContainsKey(mac))
                offers.Remove(mac);

            SendResponse(
                packet, remote, ACK, ip);

            Console.WriteLine(
                "DHCPREQUEST: " + mac +
                " -> DHCPACK: " + ip);
        }

        private static void HandleRelease(
            string mac,
            uint clientIP)
        {
            if (!leases.ContainsKey(mac))
                return;

            string ip = leases[mac].IP;

            if (clientIP != 0 &&
                IPToNumber(ip) != clientIP)
                return;

            leases.Remove(mac);

            if (offers.ContainsKey(mac))
                offers.Remove(mac);

            Console.WriteLine(
                "DHCPRELEASE: " + mac +
                " -> " + ip);
        }

        private static void SendResponse(
            byte[] request,
            IPEndPoint remote,
            byte messageType,
            string assignedIP)
        {
            byte[] response = new byte[HEADER_SIZE];

            response[0] = 2;
            response[1] = request[1];
            response[2] = request[2];
            response[3] = request[3];

            Buffer.BlockCopy(
                request, 4,
                response, 4, 4);

            Buffer.BlockCopy(
                request, 10,
                response, 10, 2);

            Buffer.BlockCopy(
                request, 24,
                response, 24, 4);

            Buffer.BlockCopy(
                request, 28,
                response, 28, 16);

            WriteIP(
                response, 16,
                IPToNumber(assignedIP));

            WriteIP(
                response, 20,
                IPToNumber(serverIP));

            response[236] = 99;
            response[237] = 130;
            response[238] = 83;
            response[239] = 99;

            List<byte> options = new List<byte>();

            AddOption(options, 53,
                new byte[] { messageType });

            AddOption(options, 54,
                IPToBytes(serverIP));

            AddOption(options, 1,
                IPToBytes(subnetMask));

            AddOption(options, 3,
                IPToBytes(gateway));

            AddOption(options, 51,
                UIntToBytes((uint)leaseTime));

            AddOption(options, 58,
                UIntToBytes((uint)(leaseTime / 2)));

            AddOption(options, 59,
                UIntToBytes((uint)(leaseTime * 7 / 8)));

            options.Add(255);

            byte[] finalPacket =
                new byte[HEADER_SIZE + options.Count];

            Buffer.BlockCopy(
                response, 0,
                finalPacket, 0,
                HEADER_SIZE);

            Buffer.BlockCopy(
                options.ToArray(), 0,
                finalPacket, HEADER_SIZE,
                options.Count);

            server.Send(
                finalPacket,
                finalPacket.Length,
                remote);
        }

        private static void AddOption(
            List<byte> options,
            byte code,
            byte[] value)
        {
            options.Add(code);
            options.Add((byte)value.Length);
            options.AddRange(value);
        }

        private static string FindAvailableIP()
        {
            for (uint ip = poolStart; ip <= poolEnd; ip++)
            {
                string address = IPToString(ip);

                bool used = false;

                foreach (LeaseInfo lease in leases.Values)
                {
                    if (lease.IP == address)
                    {
                        used = true;
                        break;
                    }
                }

                if (!used)
                {
                    bool offered = false;

                    foreach (OfferInfo offer in offers.Values)
                    {
                        if (offer.IP == address)
                        {
                            offered = true;
                            break;
                        }
                    }

                    if (!offered)
                        return address;
                }

                if (ip == uint.MaxValue)
                    break;
            }

            return "";
        }

        private static void RemoveExpiredLeases()
        {
            List<string> expired =
                new List<string>();

            foreach (KeyValuePair<string, LeaseInfo> item
                in leases)
            {
                if (item.Value.Expiration <= DateTime.UtcNow)
                    expired.Add(item.Key);
            }

            foreach (string mac in expired)
            {
                Console.WriteLine(
                    "Lease expired: " +
                    mac + " -> " + leases[mac].IP);

                leases.Remove(mac);
            }
        }

        private static void RemoveExpiredOffers()
        {
            List<string> expired =
                new List<string>();

            foreach (KeyValuePair<string, OfferInfo> item
                in offers)
            {
                if (item.Value.Expiration <= DateTime.UtcNow)
                    expired.Add(item.Key);
            }

            foreach (string mac in expired)
            {
                Console.WriteLine(
                    "Offer expired: " + mac);

                offers.Remove(mac);
            }
        }

        private static void CleanupCallback(object state)
        {
            lock (lockObject)
            {
                if (!running)
                    return;

                RemoveExpiredLeases();
                RemoveExpiredOffers();
            }
        }

        private static void ShowLeases()
        {
            lock (lockObject)
            {
                RemoveExpiredLeases();
                RemoveExpiredOffers();

                Console.WriteLine();
                Console.WriteLine("Active DHCP Leases");

                if (leases.Count == 0)
                    Console.WriteLine("No active leases.");

                foreach (KeyValuePair<string, LeaseInfo> item
                    in leases)
                {
                    Console.WriteLine(
                        item.Key + " -> " +
                        item.Value.IP +
                        " (UTC exp: " +
                        item.Value.Expiration.ToString("HH:mm:ss") +
                        ")");
                }

                Console.WriteLine();
            }
        }

        private static string GetMacAddress(byte[] packet)
        {
            if (packet.Length < 44)
                return "";

            return BitConverter.ToString(
                packet, 28, 6).Replace("-", ":");
        }

        private static uint IPToNumber(string ip)
        {
            byte[] b =
                IPAddress.Parse(ip).GetAddressBytes();

            if (b.Length != 4)
                throw new Exception("IPv4 required.");

            return ((uint)b[0] << 24) |
                   ((uint)b[1] << 16) |
                   ((uint)b[2] << 8) |
                   b[3];
        }

        private static string IPToString(uint ip)
        {
            byte[] b = new byte[4];

            b[0] = (byte)(ip >> 24);
            b[1] = (byte)(ip >> 16);
            b[2] = (byte)(ip >> 8);
            b[3] = (byte)ip;

            return new IPAddress(b).ToString();
        }

        private static uint ReadIP(byte[] data, int index)
        {
            return ((uint)data[index] << 24) |
                   ((uint)data[index + 1] << 16) |
                   ((uint)data[index + 2] << 8) |
                   data[index + 3];
        }

        private static void WriteIP(
            byte[] data,
            int index,
            uint ip)
        {
            data[index] = (byte)(ip >> 24);
            data[index + 1] = (byte)(ip >> 16);
            data[index + 2] = (byte)(ip >> 8);
            data[index + 3] = (byte)ip;
        }

        private static byte[] IPToBytes(string ip)
        {
            return IPAddress.Parse(ip).GetAddressBytes();
        }

        private static byte[] UIntToBytes(uint value)
        {
            return new byte[]
            {
                (byte)(value >> 24),
                (byte)(value >> 16),
                (byte)(value >> 8),
                (byte)value
            };
        }
    }
}