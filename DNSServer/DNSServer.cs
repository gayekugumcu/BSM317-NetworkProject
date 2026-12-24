using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace DNSServer
{
    class Program

    {
        static string ipAdresi = "127.0.0.3";

        static Dictionary<string, IPAddress> aKayitlari =
            new Dictionary<string, IPAddress>();

        static Dictionary<string, string> nsKayitlari =
            new Dictionary<string, string>();

        static UdpClient dnsServer;
        static bool calisiyor = true;

        static void Main(string[] args)
        {
            Console.Title = "DNS Server";

            // Konfigurasyon dosyasini oku
            AyarlariOku();

            // Komut satirindan IP verilirse kullan
            if (args.Length > 0)
            {
                ipAdresi = args[0];
            }

            try
            {
                IPAddress serverIP = IPAddress.Parse(ipAdresi);

                dnsServer = new UdpClient(
                    new IPEndPoint(serverIP, 53));

                Console.WriteLine(
                    "DNS listening on " + ipAdresi + ":53");

                // DNS sorgularini dinleyen thread
                Thread dnsThread = new Thread(DnsDinle);
                dnsThread.IsBackground = true;
                dnsThread.Start();

                // Kullanici komutlari
                KomutlariCalistir();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Server hatasi: " + ex.Message);
            }
        }

        // Konfigurasyon dosyasini okur
        static void AyarlariOku()
        {
            string dosyaYolu = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "DNSServer.conf");

            if (!File.Exists(dosyaYolu))
            {
                Console.WriteLine(
                    "DNSServer.conf dosyasi bulunamadi!");

                return;
            }

            string[] satirlar = File.ReadAllLines(dosyaYolu);

            foreach (string satir in satirlar)
            {
                string veri = satir.Trim();

                if (veri == "" || veri.StartsWith("#"))
                    continue;

                if (veri.StartsWith("ip="))
                {
                    ipAdresi = veri.Substring(3).Trim();
                }

                else if (veri.StartsWith("a="))
                {
                    string[] parcalar = veri.Substring(2)
                        .Split(new char[] { ' ' },
                        StringSplitOptions.RemoveEmptyEntries);

                    if (parcalar.Length == 2)
                    {
                        IPAddress adres;

                        if (IPAddress.TryParse(
                            parcalar[1], out adres))
                        {
                            aKayitlari[parcalar[0].ToLower()] = adres;
                        }
                    }
                }

                else if (veri.StartsWith("ns="))
                {
                    string[] parcalar = veri.Substring(3)
                        .Split(new char[] { ' ' },
                        StringSplitOptions.RemoveEmptyEntries);

                    if (parcalar.Length == 2)
                    {
                        nsKayitlari[parcalar[0].ToLower()] =
                            parcalar[1].ToLower();
                    }
                }
            }
        }

        // DNS paketlerini dinler
        static void DnsDinle()
        {
            IPEndPoint istemci = new IPEndPoint(
                IPAddress.Any, 0);

            while (calisiyor)
            {
                try
                {
                    byte[] gelenVeri = dnsServer.Receive(
                        ref istemci);
                    lastClient = istemci;
                    byte[] cevap = DnsCevapOlustur(gelenVeri);

                    if (cevap != null)
                    {
                        dnsServer.Send(
                            cevap,
                            cevap.Length,
                            istemci);
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (calisiyor)
                    {
                        Console.WriteLine(
                            "DNS hatasi: " + ex.Message);
                    }
                }
            }
        }

        // DNS sorgusuna cevap hazirlar
        static byte[] DnsCevapOlustur(byte[] veri)
        {
            if (veri.Length < 17)
                return null;

            ushort flags = Oku16(veri, 2);

            if ((flags & 0x8000) != 0)
                return null;

            string sorguAdi;
            int konum;

            try
            {
                sorguAdi = IsimOku(veri, 12, out konum);
            }
            catch
            {
                return null;
            }

            if (konum + 4 > veri.Length)
                return null;

            ushort qtype = Oku16(veri, konum);
            ushort qclass = Oku16(veri, konum + 2);

            int soruUzunlugu = konum + 4 - 12;

            List<byte> cevapKayitlari = new List<byte>();
            List<byte> ekKayitlar = new List<byte>();

            int cevapSayisi = 0;
            int ekSayisi = 0;
            ushort rcode = 0;

            string sonuc = "";

            if (qclass == 1 && qtype == 1)
            {
                IPAddress adres;

                if (aKayitlari.TryGetValue(
                    sorguAdi.ToLower(), out adres))
                {
                    CevapEkle(
                        cevapKayitlari,
                        1,
                        adres.GetAddressBytes());

                    cevapSayisi = 1;
                    sonuc = adres.ToString();
                }
                else
                {
                    rcode = 3;
                    sonuc = "NXDOMAIN";
                }
            }
            else if (qclass == 1 && qtype == 2)
            {
                string nsAdi;

                if (nsKayitlari.TryGetValue(
                    sorguAdi.ToLower(), out nsAdi))
                {
                    CevapEkle(
                        cevapKayitlari,
                        2,
                        IsimYaz(nsAdi));

                    cevapSayisi = 1;
                    sonuc = nsAdi;

                    IPAddress nsIP;

                    if (aKayitlari.TryGetValue(
                        nsAdi.ToLower(), out nsIP))
                    {
                        EkKayitEkle(
                            ekKayitlar,
                            nsAdi,
                            nsIP.GetAddressBytes());

                        ekSayisi = 1;
                    }
                }
                else
                {
                    rcode = 3;
                    sonuc = "NXDOMAIN";
                }
            }
            else if (qclass == 1 && qtype == 12)
            {
                bool bulundu = false;

                foreach (KeyValuePair<string, IPAddress> kayit in aKayitlari)
                {
                    byte[] ip = kayit.Value.GetAddressBytes();

                    string tersIP = ip[3] + "." +
                                    ip[2] + "." +
                                    ip[1] + "." +
                                    ip[0] + ".in-addr.arpa";

                    if (sorguAdi.ToLower() == tersIP.ToLower())
                    {
                        CevapEkle(
                            cevapKayitlari,
                            12,
                            IsimYaz(kayit.Key));

                        cevapSayisi = 1;
                        sonuc = kayit.Key;
                        bulundu = true;
                        break;
                    }
                }

                if (!bulundu)
                {
                    rcode = 3;
                    sonuc = "NXDOMAIN";
                }
            }
            else
            {
                rcode = 3;
                sonuc = "NXDOMAIN";
            }

            List<byte> paket = new List<byte>();

            // DNS baslik bilgileri
            paket.Add(veri[0]);
            paket.Add(veri[1]);

            ushort yeniFlags = (ushort)(
                0x8400 | (flags & 0x0100) | rcode);

            Yaz16(paket, yeniFlags);

            Yaz16(paket, 1);
            Yaz16(paket, cevapSayisi);
            Yaz16(paket, 0);
            Yaz16(paket, ekSayisi);

            // Soru bolumu
            for (int i = 0; i < soruUzunlugu; i++)
            {
                paket.Add(veri[12 + i]);
            }

            // Cevap bolumu
            paket.AddRange(cevapKayitlari);

            // Ek bilgi bolumu
            paket.AddRange(ekKayitlar);

            Console.WriteLine(
                "DNS query from " +
                ((IPEndPoint)lastClient).Address + ":" +
                ((IPEndPoint)lastClient).Port +
                ": " + "QTYPE" + qtype + " " +
                sorguAdi + " -> " + sonuc +
                " (" + cevapSayisi + " ans)");

            return paket.ToArray();
        }

        static EndPoint lastClient;

        // DNS cevap kaydi ekler
        static void CevapEkle(
            List<byte> paket,
            ushort tur,
            byte[] veri)
        {
            // Sorgu ismine isaret eden pointer
            paket.Add(0xC0);
            paket.Add(0x0C);

            Yaz16(paket, tur);
            Yaz16(paket, 1);

            Yaz32(paket, 300);

            Yaz16(paket, veri.Length);

            paket.AddRange(veri);
        }

        // NS kaydinin A kaydini ekler
        static void EkKayitEkle(
            List<byte> paket,
            string isim,
            byte[] adres)
        {
            paket.AddRange(IsimYaz(isim));

            Yaz16(paket, 1);
            Yaz16(paket, 1);

            Yaz32(paket, 300);

            Yaz16(paket, adres.Length);

            paket.AddRange(adres);
        }

        // DNS isim bilgisini okur
        static string IsimOku(
            byte[] veri,
            int baslangic,
            out int sonrakiKonum)
        {
            StringBuilder isim = new StringBuilder();

            int konum = baslangic;
            int geriDonus = -1;

            while (konum < veri.Length)
            {
                byte uzunluk = veri[konum];

                if (uzunluk == 0)
                {
                    konum++;

                    if (geriDonus == -1)
                        geriDonus = konum;

                    break;
                }

                if ((uzunluk & 0xC0) == 0xC0)
                {
                    if (konum + 1 >= veri.Length)
                        throw new Exception("Hatali DNS paketi");

                    int isaret = ((uzunluk & 0x3F) << 8) |
                        veri[konum + 1];

                    if (geriDonus == -1)
                        geriDonus = konum + 2;

                    konum = isaret;
                    continue;
                }

                konum++;

                if (konum + uzunluk > veri.Length)
                    throw new Exception("Hatali DNS ismi");

                if (isim.Length > 0)
                    isim.Append(".");

                isim.Append(
                    Encoding.ASCII.GetString(
                        veri, konum, uzunluk));

                konum += uzunluk;
            }

            sonrakiKonum = geriDonus;

            return isim.ToString();
        }

        // DNS isim bilgisini paket formatina cevirir
        static byte[] IsimYaz(string isim)
        {
            List<byte> veri = new List<byte>();

            string[] parcalar = isim.Split('.');

            foreach (string parca in parcalar)
            {
                byte[] karakterler =
                    Encoding.ASCII.GetBytes(parca);

                veri.Add((byte)karakterler.Length);

                veri.AddRange(karakterler);
            }

            veri.Add(0);

            return veri.ToArray();
        }

        // 16 bitlik sayiyi okur
        static ushort Oku16(byte[] veri, int konum)
        {
            return (ushort)(
                (veri[konum] << 8) |
                veri[konum + 1]);
        }

        // 16 bitlik sayiyi yazar
        static void Yaz16(List<byte> veri, int sayi)
        {
            veri.Add((byte)(sayi >> 8));
            veri.Add((byte)sayi);
        }

        // 32 bitlik sayiyi yazar
        static void Yaz32(List<byte> veri, int sayi)
        {
            veri.Add((byte)(sayi >> 24));
            veri.Add((byte)(sayi >> 16));
            veri.Add((byte)(sayi >> 8));
            veri.Add((byte)sayi);
        }

        // Kullanici komutlarini calistirir
        static void KomutlariCalistir()
        {
            while (calisiyor)
            {
                Console.WriteLine();
                Console.Write("^_^ >>>");

                string komut = Console.ReadLine();

                if (komut == null)
                    continue;

                komut = komut.Trim();

                if (komut == "show ip")
                {
                    Console.WriteLine(ipAdresi);
                }

                else if (komut.StartsWith("echo "))
                {
                    Console.WriteLine(
                        komut.Substring(5));
                }

                else if (komut == "exit" ||
                    komut == "quit")
                {
                    calisiyor = false;

                    dnsServer.Close();

                    Console.WriteLine("DNS Server kapatiliyor...");
                }

                else
                {
                    Console.WriteLine(
                        "Gecersiz komut!");
                }
            }
        }
    }
}