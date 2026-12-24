using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Config dosyasında anahtar=değer biçimini okur.
// Aynı anahtar birden fazla kez yazılabilir (örneğin DNS kayıtları).
class Settings
{
	private Dictionary<string, List<string>> values =
		new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

	public Settings(string file)
	{
		if (!File.Exists(file)) return;
		foreach (string raw in File.ReadAllLines(file))
		{
			string line = raw.Trim();
			if (line.Length == 0 || line.StartsWith("#")) continue;
			int split = line.IndexOf('=');
			if (split < 1) continue;
			string key = line.Substring(0, split).Trim();
			string value = line.Substring(split + 1).Trim();
			if (!values.ContainsKey(key)) values[key] = new List<string>();
			values[key].Add(value);
		}
	}

	public string Get(string key, string fallback)
	{
		return values.ContainsKey(key) ? values[key][0] : fallback;
	}

	public int Number(string key, int fallback, int min, int max)
	{
		int n = int.Parse(Get(key, fallback.ToString()));
		if (n < min || n > max) throw new ArgumentException("Geçersiz ayar: " + key);
		return n;
	}

	public List<string> All(string key)
	{
		return values.ContainsKey(key) ? new List<string>(values[key]) : new List<string>();
	}
}

// Bütün uygulamalarda kullanılan ortak IP ve konsol komutları.
class Host
{
	protected string ip;
	protected Host(string address) { ip = address; }
	protected virtual void OnCommand(string line) { }

	protected virtual string Execute(string line, out bool close)
	{
		close = false;
		line = (line ?? "").Trim();
		if (line.Equals("show ip", StringComparison.OrdinalIgnoreCase)) return ip;
		if (line.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
			line.Equals("quit", StringComparison.OrdinalIgnoreCase))
		{ close = true; return "Bye"; }
		if (line.StartsWith("echo ", StringComparison.OrdinalIgnoreCase))
			return line.Substring(5);
		return line.Length == 0 ? "" : "Unknown command";
	}

	protected void ConsoleLoop()
	{
		while (true)
		{
			Console.Write(">");
			string line = Console.ReadLine();
			if (line == null) return;
			OnCommand(line);
			bool close;
			Console.WriteLine(Execute(line, out close));
			if (close) return;
		}
	}
}


// TCP üzerinden HTTP/1.x isteklerini okuyup statik dosya sunar.
class HTTPServer : Host
{
	private TcpListener listener;
	private string root;
	private volatile bool running;

	HTTPServer(string address, int port, string directory) : base(address)
	{
		root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			+ Path.DirectorySeparatorChar;
		listener = new TcpListener(IPAddress.Parse(ip), port);
	}

	// Başlıkların sonundaki boş satıra kadar okur.
	static string ReadHeaders(NetworkStream stream)
	{
		StringBuilder text = new StringBuilder();
		while (text.Length < 16384)
		{
			int b = stream.ReadByte();
			if (b < 0) return null;
			text.Append((char)b);
			int n = text.Length;
			if (n >= 4 && text[n - 4] == '\r' && text[n - 3] == '\n' &&
				text[n - 2] == '\r' && text[n - 1] == '\n') return text.ToString();
		}
		return null;
	}

	static string ContentType(string path)
	{
		switch (Path.GetExtension(path).ToLowerInvariant())
		{
			case ".html": case ".htm": return "text/html; charset=utf-8";
			case ".css": return "text/css; charset=utf-8";
			case ".svg": return "image/svg+xml";
			case ".jpg": case ".jpeg": return "image/jpeg";
			case ".png": return "image/png";
			default: return "application/octet-stream";
		}
	}

	// HEAD isteğinde başlıkları gönderir, gövdeyi göndermez.
	static void Reply(NetworkStream stream, string status, string type, byte[] body, bool head)
	{
		string header = "HTTP/1.1 " + status + "\r\nContent-Type: " + type +
			"\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
		byte[] bytes = Encoding.ASCII.GetBytes(header);
		stream.Write(bytes, 0, bytes.Length);
		if (!head) stream.Write(body, 0, body.Length);
	}

	void Handle(object state)
	{
		using (TcpClient client = (TcpClient)state)
		{
			try
			{
				client.ReceiveTimeout = 5000;
				client.SendTimeout = 5000;
				NetworkStream stream = client.GetStream();
				string request = ReadHeaders(stream);
				string first = request == null ? "" : request.Split(new string[] { "\r\n" }, StringSplitOptions.None)[0];
				string[] parts = first.Split(' ');
				bool head = parts.Length > 0 && parts[0] == "HEAD";
				if (parts.Length != 3 || (parts[0] != "GET" && !head) ||
					(parts[2] != "HTTP/1.0" && parts[2] != "HTTP/1.1") || !parts[1].StartsWith("/"))
				{
					Reply(stream, "400 Bad Request", "text/plain", Encoding.ASCII.GetBytes("400 Bad Request"), head);
					Console.WriteLine("HTTP 400");
					return;
				}
				string url;
				try { url = Uri.UnescapeDataString(parts[1].Split('?')[0]); }
				catch (UriFormatException) { Reply(stream, "400 Bad Request", "text/plain", Encoding.ASCII.GetBytes("400 Bad Request"), head); return; }
				// .., ters eğik çizgi ve sürücü adlarıyla kök klasörden çıkmayı engeller.
				string[] segments = url.Split('/');
				bool bad = url.IndexOf('\\') >= 0 || url.IndexOf(':') >= 0 || url.IndexOf('\0') >= 0;
				foreach (string segment in segments) if (segment == ".." || segment == ".") bad = true;
				string path = null;
				if (!bad)
				{
					try
					{
						string relative = url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
						if (relative.Length == 0 || url.EndsWith("/")) relative = Path.Combine(relative, "index.html");
						path = Path.GetFullPath(Path.Combine(root, relative));
						if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) bad = true;
					}
					catch (ArgumentException) { bad = true; }
					catch (NotSupportedException) { bad = true; }
				}
				if (bad)
				{
					Reply(stream, "400 Bad Request", "text/plain", Encoding.ASCII.GetBytes("400 Bad Request"), head);
					Console.WriteLine("HTTP 400 " + url);
				}
				else if (!File.Exists(path))
				{
					Reply(stream, "404 Not Found", "text/plain", Encoding.ASCII.GetBytes("404 Not Found"), head);
					Console.WriteLine("HTTP 404 " + url);
				}
				else
				{
					byte[] data = File.ReadAllBytes(path);
					Reply(stream, "200 OK", ContentType(path), data, head);
					Console.WriteLine("HTTP " + parts[0] + " " + url + " -> 200 (" + data.Length + " bytes)");
				}
			}
			catch (IOException e) { Console.WriteLine("HTTP: " + e.Message); }
			catch (SocketException e) { Console.WriteLine("HTTP: " + e.Message); }
			catch (UnauthorizedAccessException e) { Console.WriteLine("HTTP: " + e.Message); }
		}
	}

	void AcceptLoop()
	{
		while (running)
		{
			try { ThreadPool.QueueUserWorkItem(Handle, listener.AcceptTcpClient()); }
			catch (SocketException e) { if (running) Console.WriteLine("HTTP: " + e.Message); }
			catch (ObjectDisposedException) { return; }
		}
	}
	void Run()
	{
		listener.Start(); running = true;
		Thread t = new Thread(AcceptLoop); t.IsBackground = true; t.Start();
		Console.WriteLine("HTTP listening on " + listener.LocalEndpoint + " root=" + root);
		try { ConsoleLoop(); } finally { running = false; listener.Stop(); }
	}
	static void Main(string[] args)
	{
		try
		{
			Settings cfg = new Settings("HTTPServer.conf");
			new HTTPServer(args.Length > 0 ? args[0] : cfg.Get("ip", "127.0.0.4"),
				cfg.Number("port", 80, 1, 65535), cfg.Get("root", "www")).Run();
		}
		catch (Exception e) { Console.WriteLine("Error: " + e.Message); }
	}
}