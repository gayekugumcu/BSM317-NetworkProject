
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LoggerHost
{
    class Program
    {
        static string ip = "127.0.0.9";
        static string logServerIP = "127.0.0.5";
        static int logServerPort = 5514;

        static UdpClient udpClient;
        static IPEndPoint logServer;

        static void Main(string[] args)
        {
            Console.Title = "LoggerHost";
            Console.OutputEncoding = Encoding.UTF8;

            try
            {
                LoadConfig();

                IPAddress localAddress;
                IPAddress serverAddress;

                if (!IPAddress.TryParse(ip, out localAddress) ||
                    localAddress.AddressFamily != AddressFamily.InterNetwork ||
                    !IPAddress.IsLoopback(localAddress))
                {
                    Console.WriteLine("Gecersiz Host IP adresi.");
                    return;
                }

                if (!IPAddress.TryParse(logServerIP, out serverAddress) ||
                    serverAddress.AddressFamily != AddressFamily.InterNetwork ||
                    !IPAddress.IsLoopback(serverAddress))
                {
                    Console.WriteLine("Gecersiz LogServer IP adresi.");
                    return;
                }

                udpClient = new UdpClient(
                    new IPEndPoint(localAddress, 0));

                logServer = new IPEndPoint(
                    serverAddress, logServerPort);

                Console.WriteLine(
                    "LoggerHost starting. IP={0}, LogServer={1}:{2}",
                    ip, logServerIP, logServerPort);

                SendLog("LoggerHost (" + ip + ") starting.");

                CommandLoop();

                SendLog("LoggerHost (" + ip + ") exiting.");

                Console.WriteLine("exiting...");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Hata: " + ex.Message);
            }
            finally
            {
                if (udpClient != null)
                {
                    udpClient.Close();
                }
            }
        }

        static void LoadConfig()
        {
            string file = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "LoggerHost.conf");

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
                else if (key == "logserverip")
                {
                    logServerIP = value;
                }
                else if (key == "logserverport")
                {
                    if (int.TryParse(value, out number) &&
                        number > 0 && number <= 65535)
                    {
                        logServerPort = number;
                    }
                }
            }
        }

        static bool SendLog(string message)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(message);

                udpClient.Send(
                    data, data.Length, logServer);

                return true;
            }
            catch (SocketException ex)
            {
                Console.WriteLine(
                    "UDP hatasi: " + ex.Message);

                return false;
            }
        }

        static void CommandLoop()
        {
            while (true)
            {
                Console.Write("^_^ >>>");

                string command = Console.ReadLine();

                if (command == null)
                {
                    break;
                }

                command = command.Trim();

                if (command.Length == 0)
                {
                    continue;
                }

                string lower = command.ToLowerInvariant();

                if (lower.StartsWith("log "))
                {
                    string message = command.Substring(4).Trim();

                    if (SendLog("source=CONSOLE event=" + message))
                    {
                        Console.WriteLine("Log sent.");
                    }

                    continue;
                }

                SendLog("source=CONSOLE cmd=" +
                    command.Replace(' ', '_'));

                if (lower == "show ip")
                {
                    Console.WriteLine("IP: " + ip);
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
                    Console.WriteLine("echo <mesaj>");
                    Console.WriteLine("log <mesaj>");
                    Console.WriteLine("exit");
                    Console.WriteLine("quit");
                }
                else if (lower == "log")
                {
                    Console.WriteLine("Kullanim: log <mesaj>");
                }
                else
                {
                    Console.WriteLine("Bilinmeyen komut.");
                }
            }
        }
    }
}
