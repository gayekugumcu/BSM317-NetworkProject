using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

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

			if (!values.ContainsKey(key))
				values[key] = new List<string>();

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

		if (n < min || n > max)
			throw new ArgumentException("Geçersiz ayar: " + key);

		return n;
	}

	public List<string> All(string key)
	{
		return values.ContainsKey(key)
			? new List<string>(values[key])
			: new List<string>();
	}
}

class Host
{
	protected string ip;

	protected Host(string address) { ip = address; }

	protected virtual void OnCommand(string line) { }

	protected virtual string Execute(string line, out bool close)
	{
		close = false;
		line = (line ?? "").Trim();

		if (line.Equals("show ip", StringComparison.OrdinalIgnoreCase))
			return ip;

		if (line.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
			line.Equals("quit", StringComparison.OrdinalIgnoreCase))
		{
			close = true;
			return "Bye";
		}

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

class HTTPServer : Host
{
	private TcpListener listener;
	private string root, index;
	private volatile bool running;

	HTTPServer(string address, int port, string directory, string indexFile)
		: base(address)
	{
		root = Path.GetFullPath(
			Path.Combine(AppDomain.CurrentDomain.BaseDirectory, directory))
			.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			+ Path.DirectorySeparatorChar;

		if (!SafeName(indexFile))
			throw new ArgumentException("Geçersiz index dosyası.");

		index = indexFile;
		listener = new TcpListener(IPAddress.Parse(ip), port);
	}

	static string ReadHeaders(NetworkStream stream)
	{
		StringBuilder text = new StringBuilder();

		while (text.Length < 16384)
		{
			int b = stream.ReadByte();
			if (b < 0) return null;

			text.Append((char)b);
			int n = text.Length;

			if (n >= 4 &&
				text[n - 4] == '\r' &&
				text[n - 3] == '\n' &&
				text[n - 2] == '\r' &&
				text[n - 1] == '\n')
				return text.ToString();
		}

		return null;
	}

	static string ContentType(string path)
	{
		switch (Path.GetExtension(path).ToLowerInvariant())
		{
			case ".html":
			case ".htm": return "text/html; charset=utf-8";
			case ".jpg":
			case ".jpeg": return "image/jpeg";
			case ".png": return "image/png";
			case ".css": return "text/css; charset=utf-8";
			case ".svg": return "image/svg+xml";
			default: return "application/octet-stream";
		}
	}

	static bool SafeName(string name)
	{
		return !string.IsNullOrWhiteSpace(name) &&
			   name != "." && name != ".." &&
			   !name.EndsWith(".") && !name.EndsWith(" ") &&
			   name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
	}

	string FindPath(string url)
	{
		try
		{
			string relative = Uri.UnescapeDataString(url.Split('?')[0])
				.TrimStart('/');

			if (relative.Length == 0 || relative.EndsWith("/"))
				relative += index;

			string path = root;

			foreach (string segment in relative.Split('/'))
			{
				if (!SafeName(segment)) return null;

				path = Path.Combine(path, segment);

				if ((File.Exists(path) || Directory.Exists(path)) &&
					(File.GetAttributes(path) &
					 FileAttributes.ReparsePoint) != 0)
					return null;
			}

			path = Path.GetFullPath(path);

			return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
				? path : null;
		}
		catch (ArgumentException) { return null; }
		catch (NotSupportedException) { return null; }
	}

	static void Reply(NetworkStream stream, string status,
		string type, byte[] body, bool head)
	{
		string header = "HTTP/1.1 " + status +
			"\r\nContent-Type: " + type +
			"\r\nContent-Length: " + body.Length +
			"\r\nConnection: close\r\n\r\n";

		byte[] bytes = Encoding.ASCII.GetBytes(header);

		stream.Write(bytes, 0, bytes.Length);

		if (!head)
			stream.Write(body, 0, body.Length);
	}

	void Handle(object state)
	{
		using (TcpClient client = (TcpClient)state)
		{
			try
			{
				client.ReceiveTimeout = 60000;
				client.SendTimeout = 60000;

				NetworkStream stream = client.GetStream();
				string request = ReadHeaders(stream);

				string first = request == null ? "" :
					request.Split(new string[] { "\r\n" },
					StringSplitOptions.None)[0];

				string[] parts = first.Split(' ');
				bool head = parts[0] == "HEAD";

				string status = "400 Bad Request";
				string type = "text/plain";
				string url = "";
				byte[] body = Encoding.ASCII.GetBytes(status);

				if (parts.Length == 3 &&
					(parts[0] == "GET" || head) &&
					(parts[2] == "HTTP/1.0" ||
					 parts[2] == "HTTP/1.1") &&
					parts[1].StartsWith("/"))
				{
					url = parts[1];
					string path = FindPath(url);

					if (path == null)
					{
						status = "400 Bad Request";
					}
					else if (!File.Exists(path))
					{
						status = "404 Not Found";
					}
					else
					{
						status = "200 OK";
						type = ContentType(path);
						body = File.ReadAllBytes(path);
					}
				}

				if (status != "200 OK")
					body = Encoding.ASCII.GetBytes(status);

				Reply(stream, status, type, body, head);

				Console.WriteLine(
					"HTTP " + parts[0] + " " + url +
					" -> " + status + " (" + body.Length + " bytes)");
			}
			catch (IOException e)
			{
				Console.WriteLine("HTTP: " + e.Message);
			}
			catch (SocketException e)
			{
				Console.WriteLine("HTTP: " + e.Message);
			}
			catch (UnauthorizedAccessException e)
			{
				Console.WriteLine("HTTP: " + e.Message);
			}
		}
	}

	void AcceptLoop()
	{
		while (running)
		{
			try
			{
				ThreadPool.QueueUserWorkItem(
					Handle, listener.AcceptTcpClient());
			}
			catch (SocketException e)
			{
				if (running) Console.WriteLine(e.Message);
			}
			catch (ObjectDisposedException) { return; }
		}
	}

	void Run()
	{
		listener.Start();
		running = true;

		Thread t = new Thread(AcceptLoop);
		t.IsBackground = true;
		t.Start();

		Console.WriteLine("HTTP listening on " +
			listener.LocalEndpoint + " root=" + root);

		try { ConsoleLoop(); }
		finally
		{
			running = false;
			listener.Stop();
		}
	}

	static void Main(string[] args)
	{
		try
		{
			Settings cfg = new Settings(Path.Combine(
				AppDomain.CurrentDomain.BaseDirectory, "HTTPServer.conf"));

			new HTTPServer(
				args.Length > 0 ? args[0] : cfg.Get("ip", "127.0.0.4"),
				cfg.Number("port", 80, 1, 65535),
				cfg.Get("root", "www"),
				cfg.Get("index", "index.html")
			).Run();
		}
		catch (Exception e)
		{
			Console.WriteLine("Error: " + e.Message);
		}
	}
}