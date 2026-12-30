using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading;

namespace PotatoLauncher.Services
{
    /// <summary>Centralized HTTPS downloads with TLS 1.2, bounded retries and atomic file replacement.</summary>
    public static class NetworkDownloadService
    {
        private const int MaxAttempts = 3;
        private const int TimeoutMs = 120000;
        private const int MaxTextBytes = 4 * 1024 * 1024;

        static NetworkDownloadService()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public static string DownloadText(string url)
        {
            Uri uri = ValidateHttps(url);
            Exception last = null;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(uri);
                    request.UserAgent = "PotatoLauncher/0.61.0";
                    request.Timeout = TimeoutMs;
                    request.ReadWriteTimeout = TimeoutMs;
                    request.AllowAutoRedirect = true;
                    request.MaximumAutomaticRedirections = 5;
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        EnsureHttpsRedirect(response);
                        using (var stream = response.GetResponseStream())
                        using (var memory = new MemoryStream())
                        {
                            byte[] buffer = new byte[81920];
                            int read;
                            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                if (memory.Length + read > MaxTextBytes)
                                    throw new InvalidDataException("Сетевой ответ превышает допустимый размер.");
                                memory.Write(buffer, 0, read);
                            }
                            return Encoding.UTF8.GetString(memory.ToArray());
                        }
                    }
                }
                catch (WebException ex)
                {
                    last = ex;
                    var response = ex.Response as HttpWebResponse;
                    int status = response == null ? 0 : (int)response.StatusCode;
                    if (status != 0 && status != 408 && status != 429 && status < 500) throw;
                }
                catch (IOException ex) { last = ex; }
                if (attempt < MaxAttempts - 1) Thread.Sleep(1000 * (attempt + 1));
            }
            throw new IOException("Не удалось получить данные после трёх попыток.", last);
        }

        public static void DownloadInstaller(string url, string destination, long minimumLength)
        {
            Uri uri = ValidateHttps(url);
            string directory = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(directory)) throw new InvalidDataException("Не задан каталог загрузки.");
            Directory.CreateDirectory(directory);
            if (IsValidInstaller(destination, minimumLength)) return;

            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
            Exception last = null;
            try
            {
                for (int attempt = 0; attempt < MaxAttempts; attempt++)
                {
                    try
                    {
                        if (File.Exists(temporary)) File.Delete(temporary);
                        var request = (HttpWebRequest)WebRequest.Create(uri);
                        request.UserAgent = "PotatoLauncher/0.61.0";
                        request.Timeout = TimeoutMs;
                        request.ReadWriteTimeout = TimeoutMs;
                        request.AllowAutoRedirect = true;
                        request.MaximumAutomaticRedirections = 5;
                        using (var response = (HttpWebResponse)request.GetResponse())
                        {
                            EnsureHttpsRedirect(response);
                            using (var input = response.GetResponseStream())
                            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                byte[] buffer = new byte[81920];
                                int read;
                                while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
                                output.Flush();
                            }
                        }
                        if (!IsValidInstaller(temporary, minimumLength))
                            throw new InvalidDataException("Скачанный установщик повреждён или не является корректным JAR-архивом.");
                        if (File.Exists(destination)) File.Replace(temporary, destination, null);
                        else File.Move(temporary, destination);
                        return;
                    }
                    catch (WebException ex)
                    {
                        last = ex;
                        var response = ex.Response as HttpWebResponse;
                        int status = response == null ? 0 : (int)response.StatusCode;
                        if (status != 0 && status != 408 && status != 429 && status < 500) throw;
                    }
                    catch (IOException ex) { last = ex; }
                    catch (InvalidDataException ex) { last = ex; }
                    if (attempt < MaxAttempts - 1) Thread.Sleep(1000 * (attempt + 1));
                }
                throw new IOException("Не удалось загрузить установщик после трёх попыток.", last);
            }
            finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch { } }
        }

        private static bool IsValidInstaller(string path, long minimumLength)
        {
            if (!File.Exists(path) || new FileInfo(path).Length < minimumLength) return false;
            try { using (var archive = ZipFile.OpenRead(path)) return archive.Entries.Count > 0; }
            catch { return false; }
        }

        private static Uri ValidateHttps(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Разрешены только HTTPS-ссылки загрузки.");
            return uri;
        }

        private static void EnsureHttpsRedirect(HttpWebResponse response)
        {
            if (response.ResponseUri == null || response.ResponseUri.Scheme != Uri.UriSchemeHttps)
                throw new WebException("Сервер перенаправил загрузку на небезопасный HTTP-адрес.");
        }
    }
}
