
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LogServer
{
    class Program
    {
        static string ip = "127.0.0.5";
        static int port = 5514;
        static int maxLogs = 100;

        static UdpClient udpServer;
        static volatile bool running = true;

        static Queue<string> logs = new Queue<string>();
        static readonly object logLock = new object();

        static void Main(string[] args)
        {
            Console.Title = "LogServer";
            Console.OutputEncoding = Encoding.UTF8;

            try
            {
                LoadConfig();

                if (args.Length > 0)
                {
                    ip = args[0];
                }

                IPAddress address;

                if (!IPAddress.TryParse(ip, out address) ||
                    address.AddressFamily != AddressFamily.InterNetwork ||
                    !IPAddress.IsLoopback(address))
                {
                    Console.WriteLine("Gecersiz IP adresi.");
                    return;
                }

                udpServer = new UdpClient(
                    new IPEndPoint(address, port));

                Console.WriteLine(
                    "LogServer baslatildi. IP={0}, UDP={1}",
                    ip, port);

                Thread listener = new Thread(ListenLogs);
                listener.IsBackground = true;
                listener.Start();

                CommandLoop();

                running = false;
                udpServer.Close();
                listener.Join();

                Console.WriteLine("LogServer kapatildi.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Hata: " + ex.Message);
            }
            finally
            {
                running = false;

                if (udpServer != null)
                {
                    udpServer.Close();
                }
            }
        }

        static void LoadConfig()
        {
            string file = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "LogServer.conf");

            if (!File.Exists(file))
            {
                return;
            }

            foreach (string raw in File.ReadAllLines(file))
            {
                string line = raw.Trim();

                if (line.Length == 0 || line.StartsWith("#"))
                {
                    continue;
                }

                string[] parts = line.Split(
                    new char[] { '=' }, 2);

                if (parts.Length != 2)
                {
                    continue;
                }

                string key = parts[0].Trim().ToLowerInvariant();
                string value = parts[1].Trim();

                int number;

                if (key == "ip")
                {
                    ip = value;
                }
                else if (key == "port")
                {
                    if (int.TryParse(value, out number) &&
                        number > 0 && number <= 65535)
                    {
                        port = number;
                    }
                }
                else if (key == "maxlogs")
                {
                    if (int.TryParse(value, out number) &&
                        number > 0)
                    {
                        maxLogs = number;
                    }
                }
            }
        }

        static void ListenLogs()
        {
            IPEndPoint sender = new IPEndPoint(
                IPAddress.Any, 0);

            while (running)
            {
                try
                {
                    byte[] data = udpServer.Receive(ref sender);

                    string message = Encoding.UTF8.GetString(data);

                    string log = string.Format(
                        "[{0}] host={1} msg={2}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        sender.Address,
                        message);

                    lock (logLock)
                    {
                        while (logs.Count >= maxLogs)
                        {
                            logs.Dequeue();
                        }

                        logs.Enqueue(log);

                        Console.WriteLine();
                        Console.WriteLine(log);
                        Console.Write("> ");
                    }
                }
                catch (SocketException ex)
                {
                    if (running)
                    {
                        Console.WriteLine(
                            "UDP hatasi: " + ex.Message);
                    }

                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }

        static void CommandLoop()
        {
            while (running)
            {
                Console.Write("^_^ >>>");

                string command = Console.ReadLine();

                if (command == null)
                {
                    break;
                }

                command = command.Trim();

                string lower = command.ToLowerInvariant();

                if (lower == "show ip")
                {
                    Console.WriteLine("IP: " + ip);
                }
                else if (lower == "show logs")
                {
                    ShowLogs();
                }
                else if (lower.StartsWith("echo "))
                {
                    Console.WriteLine(command.Substring(5));
                }
                else if (lower == "exit" || lower == "quit")
                {
                    break;
                }
                else if (lower == "help")
                {
                    Console.WriteLine("show ip");
                    Console.WriteLine("show logs");
                    Console.WriteLine("echo <mesaj>");
                    Console.WriteLine("exit");
                    Console.WriteLine("quit");
                }
                else if (command.Length > 0)
                {
                    Console.WriteLine("Bilinmeyen komut.");
                }
            }
        }

        static void ShowLogs()
        {
            lock (logLock)
            {
                if (logs.Count == 0)
                {
                    Console.WriteLine("Henuz log kaydi yok.");
                    return;
                }

                foreach (string log in logs)
                {
                    Console.WriteLine(log);
                }
            }
        }
    }
}
