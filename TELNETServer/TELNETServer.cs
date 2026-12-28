using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;


class Host
{
    protected string ip;
    protected string prompt = "^_^>>>";
    protected Host(string address) { ip = address; }
    protected static string Execute(string line, string address, out bool close)
    {
        close = false;
        line = (line ?? "").Trim();
        if (line.Equals("show ip", StringComparison.OrdinalIgnoreCase)) return address;
        if (line.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
            line.Equals("quit", StringComparison.OrdinalIgnoreCase))
        { close = true; return "Bye"; }
        if (line.StartsWith("echo ", StringComparison.OrdinalIgnoreCase)) return line.Substring(5);
        if (line.Length == 0) return "";
        if (line.Equals("help", StringComparison.OrdinalIgnoreCase))
            return "show ip | echo <message> | exit | quit | help";
        return "Unknown command";
    }
    protected void ConsoleLoop()
    {
        while (true)
        {
            Console.Write(prompt);
            string line = Console.ReadLine();
            if (line == null) return;
            bool close;
            Console.WriteLine(Execute(line, ip, out close));
            if (close) return;
        }
    }
}

class TELNETServer : Host
{
    private TcpListener listener;
    private volatile bool running;
    private int port;
    TELNETServer(string address, int p) : base(address) { port = p; }
    void AcceptClients()
    {
        while (running)
        {
            try
            {
                TcpClient client = listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(delegate (object state) { HandleClient((TcpClient)state); }, client);
            }
            catch (SocketException) { if (running) Console.WriteLine("Accept failed"); }
            catch (ObjectDisposedException) { return; }
        }
    }
    static void Negotiate(
        NetworkStream stream, byte command, byte option)
    {
        byte[] bytes = { 255, command, option };
        stream.Write(bytes, 0, bytes.Length);
    }
    static string ReadCommand(
        NetworkStream stream,
        ref bool echoEnabled,
        ref bool echoOffered,
        ref bool skipCrFollower)
    {
        StringBuilder line = new StringBuilder();

        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0) return null;
            if (b == 255)
            {
                int command = stream.ReadByte();

                if (command < 0) return null;

                if (command == 251 || command == 252 ||
                    command == 253 || command == 254)
                {
                    int option = stream.ReadByte();
                    if (option < 0) return null;
                    if (command == 253)
                    {
                        if (option == 1)
                        {
                            if (!echoEnabled && !echoOffered)
                                Negotiate(stream, 251, 1);

                            echoEnabled = true;
                            echoOffered = false;
                        }
                        else
                        {
                            Negotiate(stream, 252, (byte)option);
                        }
                    }   
                    else if (command == 254 && option == 1)
                    {
                        if (echoEnabled)
                            Negotiate(stream, 252, 1);

                        echoEnabled = false;
                        echoOffered = false;
                    }
                    else if (command == 251)
                    {
                        Negotiate(stream, 254, (byte)option);
                    }
                }
                else if (command == 250)
                {
              
                    while (true)
                    {
                        int c = stream.ReadByte();

                        if (c < 0) return null;
                        if (c != 255) continue;

                        int next = stream.ReadByte();

                        if (next < 0) return null;
                        if (next == 240) break;
                    }
                }
                continue;
            }

            if (skipCrFollower)
            {
                skipCrFollower = false;

                if (b == 10 || b == 0) continue;
            }
            if (b == 13 || b == 10)
            {
                skipCrFollower = (b == 13);

                if (echoEnabled)
                    Send(stream, "\r\n");

                return line.ToString();
            }

            if (b == 8 || b == 127)
            {
                if (line.Length > 0)
                {
                    line.Length--;

                    if (echoEnabled)
                        Send(stream, "\b \b");
                }
                continue;
            }

            if (b >= 32 && b <= 126 && line.Length < 4096)
            {
                line.Append((char)b);

                if (echoEnabled)
                    stream.WriteByte((byte)b);
            }
        }
    }
    static void Send(NetworkStream stream, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }
    void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                string remote =
                    client.Client.RemoteEndPoint.ToString();

                Console.WriteLine("Accepted " + remote);

                NetworkStream stream = client.GetStream();

                bool echoEnabled = false;
                bool echoOffered = true;
                bool skipCrFollower = false;

                Negotiate(stream, 251, 1);

                while (true)
                {
                    Send(stream, prompt);       
                    string line = ReadCommand(
                        stream,
                        ref echoEnabled,
                        ref echoOffered,
                        ref skipCrFollower
                    );

                    if (line == null) break;

                    Console.WriteLine(
                        "TELNET (" + remote + "): " + line
                    );

                    bool close;

                    string result = Execute(line, ip, out close);

                    Send(stream, result + "\r\n");

                    if (close) break;
                }
            }
            catch (IOException)
            {
                Console.WriteLine("Client disconnected");
            }
            catch (SocketException)
            {
                Console.WriteLine("Client disconnected");
            }
        }
    }

    void Run()
    {
        listener = new TcpListener(IPAddress.Parse(ip), port);
        listener.Start();
        running = true;
        Thread thread = new Thread(AcceptClients);
        thread.IsBackground = true;
        thread.Start();
        Console.WriteLine("TELNET listening on " + ip + ":" + port);
        ConsoleLoop();
        running = false;
        listener.Stop();
    }

    static void Main(string[] args)
    {
        try
        {
            string ip = "127.0.0.1";
            int port = 23;
            string prompt = "^_^>>>";
            if (File.Exists("TELNETServer.conf"))
                foreach (string raw in File.ReadAllLines("TELNETServer.conf"))
                {
                    string[] pair = raw.Split(new char[] { '=' }, 2);
                    if (pair.Length != 2) continue;
                    if (pair[0].Trim() == "ip") ip = pair[1].Trim();
                    if (pair[0].Trim() == "port") port = int.Parse(pair[1].Trim());
                    if (pair[0].Trim() == "prompt") prompt = pair[1].Trim();
                }
            if (args.Length > 0) ip = args[0];
            if (args.Length > 1) port = int.Parse(args[1]);
            TELNETServer server = new TELNETServer(ip, port);
            server.prompt = prompt;
            server.Run();
        }
        catch (Exception e) { Console.WriteLine("Error: " + e.Message); }
    }
}