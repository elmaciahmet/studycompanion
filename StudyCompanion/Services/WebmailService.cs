using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StudyCompanion.Models;

namespace StudyCompanion.Services
{
    public sealed class WebmailService
    {
        private const string ImapHost = "mail.tu-berlin.de";
        private const int ImapPort = 993;

        public sealed record WebmailFetchResult(
            bool Connected,
            int UnreadCount,
            List<MailSummary> Mails,
            string? Warning);

        public async Task<WebmailFetchResult> FetchInboxSummaryAsync(
            string username,
            string password,
            int maxMessages = 20,
            CancellationToken ct = default)
        {
            List<MailSummary> mails = new();
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                return new WebmailFetchResult(false, 0, mails, "Für TU-Webmail (IMAP) wird das TU-Passwort benötigt.");
            }

            try
            {
                using ImapSession session = await ConnectAndLoginAsync(username, password, ct).ConfigureAwait(false);
                if (!session.IsAuthenticated)
                {
                    return new WebmailFetchResult(false, 0, mails, "TU-Webmail-Anmeldung (IMAP) fehlgeschlagen.");
                }

                List<string> examineLines = await session.SendCommandAsync("EXAMINE INBOX", ct).ConfigureAwait(false);
                int exists = 0;
                foreach (string line in examineLines)
                {
                    Match m = Regex.Match(line, @"^\*\s+(\d+)\s+EXISTS", RegexOptions.IgnoreCase);
                    if (m.Success) exists = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                }

                int unreadCount = 0;
                foreach (string line in await session.SendCommandAsync("SEARCH UNSEEN", ct).ConfigureAwait(false))
                {
                    if (line.StartsWith("* SEARCH", StringComparison.OrdinalIgnoreCase))
                    {
                        string nums = line["* SEARCH".Length..].Trim();
                        if (!string.IsNullOrWhiteSpace(nums))
                        {
                            unreadCount += nums.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                        }
                    }
                }

                if (exists > 0)
                {
                    int startSeq = Math.Max(1, exists - maxMessages + 1);
                    List<string> fetchLines = await session.SendCommandAsync(
                        $"FETCH {startSeq}:{exists} (UID FLAGS BODY.PEEK[HEADER.FIELDS (FROM TO SUBJECT DATE)])", ct)
                        .ConfigureAwait(false);
                    mails = ParseFetchHeaders(fetchLines);
                    mails.Reverse();
                }

                try { await session.SendCommandAsync("LOGOUT", ct).ConfigureAwait(false); } catch { }
                return new WebmailFetchResult(true, unreadCount, mails, null);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return new WebmailFetchResult(false, 0, mails, "TU-Webmail: Zeitüberschreitung (mail.tu-berlin.de:993).");
            }
            catch (Exception ex)
            {
                return new WebmailFetchResult(false, 0, mails, $"TU-Webmail-Fehler: {ex.Message}");
            }
        }

        public async Task<string> FetchMessageBodyAsync(
            string username,
            string password,
            uint uid,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || uid == 0)
            {
                return string.Empty;
            }

            try
            {
                using ImapSession session = await ConnectAndLoginAsync(username, password, ct).ConfigureAwait(false);
                if (!session.IsAuthenticated)
                {
                    return "Anmeldung bei TU-Webmail fehlgeschlagen.";
                }

                await session.SendCommandAsync("EXAMINE INBOX", ct).ConfigureAwait(false);
                List<string> lines = await session.SendCommandAsync(
                    $"UID FETCH {uid} (BODY.PEEK[]<0.65536>)", ct).ConfigureAwait(false);

                try { await session.SendCommandAsync("LOGOUT", ct).ConfigureAwait(false); } catch { }

                StringBuilder rawMsg = new();
                bool insideBody = false;
                foreach (string line in lines)
                {
                    if (!insideBody)
                    {
                        if (line.StartsWith("*", StringComparison.Ordinal) &&
                            line.Contains("BODY[]", StringComparison.OrdinalIgnoreCase))
                        {
                            insideBody = true;
                        }
                        continue;
                    }

                    if (line.Trim() == ")" || Regex.IsMatch(line, @"^A\d{4}\s+(OK|NO|BAD)\b"))
                    {
                        break;
                    }

                    rawMsg.AppendLine(line);
                }

                string parsed = ExtractBestMimeBody(rawMsg.ToString());
                return string.IsNullOrWhiteSpace(parsed) ? "Kein lesbarer Nachrichtentext gefunden." : parsed;
            }
            catch (Exception ex)
            {
                return $"Nachricht konnte nicht geladen werden: {ex.Message}";
            }
        }

        private static string ExtractBestMimeBody(string rawMessage)
        {
            (string headers, string body) = SplitHeadersAndBody(rawMessage);
            string contentType = GetHeader(headers, "Content-Type");
            string encoding = GetHeader(headers, "Content-Transfer-Encoding");
            string charset = ExtractParam(contentType, "charset") ?? "utf-8";

            if (contentType.Contains("multipart/", StringComparison.OrdinalIgnoreCase))
            {
                string? boundary = ExtractParam(contentType, "boundary");
                if (!string.IsNullOrWhiteSpace(boundary))
                {
                    string[] parts = body.Split($"--{boundary}", StringSplitOptions.None);
                    string? htmlFallback = null;

                    foreach (string part in parts.Skip(1))
                    {
                        if (part.StartsWith("--", StringComparison.Ordinal)) break;
                        string trimmed = part.TrimStart('\r', '\n');
                        (string pHeaders, string pBody) = SplitHeadersAndBody(trimmed);
                        string pType = GetHeader(pHeaders, "Content-Type");
                        string pEnc = GetHeader(pHeaders, "Content-Transfer-Encoding");
                        string pCharset = ExtractParam(pType, "charset") ?? charset;

                        if (pType.Contains("multipart/", StringComparison.OrdinalIgnoreCase))
                        {
                            string nested = ExtractBestMimeBody(trimmed);
                            if (!string.IsNullOrWhiteSpace(nested)) return nested;
                        }
                        else if (string.IsNullOrWhiteSpace(pType) || pType.Contains("text/plain", StringComparison.OrdinalIgnoreCase))
                        {
                            return DecodePart(pBody, pEnc, pCharset).Trim();
                        }
                        else if (pType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                        {
                            htmlFallback ??= HtmlToReadableText(DecodePart(pBody, pEnc, pCharset));
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(htmlFallback)) return htmlFallback;
                }
            }

            string decoded = DecodePart(body, encoding, charset);
            return contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase)
                ? HtmlToReadableText(decoded)
                : decoded.Trim();
        }

        private static (string Headers, string Body) SplitHeadersAndBody(string raw)
        {
            int idx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (idx >= 0) return (raw[..idx], raw[(idx + 4)..]);
            idx = raw.IndexOf("\n\n", StringComparison.Ordinal);
            if (idx >= 0) return (raw[..idx], raw[(idx + 2)..]);
            return (string.Empty, raw);
        }

        private static string GetHeader(string rawHeaders, string name)
        {
            string unfolded = Regex.Replace(rawHeaders, @"\r?\n[ \t]+", " ");
            Match m = Regex.Match(unfolded, $@"^{Regex.Escape(name)}\s*:\s*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : string.Empty;
        }

        private static string? ExtractParam(string headerValue, string paramName)
        {
            Match m = Regex.Match(headerValue, $@"\b{Regex.Escape(paramName)}\s*=\s*(?:""([^""]+)""|([^\s;]+))", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }

        private static string DecodePart(string body, string transferEncoding, string charset)
        {
            Encoding enc = ResolveEncoding(charset);
            if (transferEncoding.Contains("base64", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string clean = Regex.Replace(body, @"\s+", string.Empty);
                    return enc.GetString(Convert.FromBase64String(clean));
                }
                catch { }
            }
            if (transferEncoding.Contains("quoted-printable", StringComparison.OrdinalIgnoreCase))
            {
                return DecodeQuotedPrintable(body, enc);
            }
            return body;
        }

        private static string HtmlToReadableText(string html)
        {
            string text = Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"</(p|div|li|tr|h[1-6])>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<[^>]+>", " ");
            text = WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, @"[ \t]+", " ");
            text = Regex.Replace(text, @"\n{3,}", "\n\n");
            return text.Trim();
        }

        private static async Task<ImapSession> ConnectAndLoginAsync(string username, string password, CancellationToken ct)
        {
            ImapSession session = await ImapSession.ConnectAsync(ImapHost, ImapPort, ct).ConfigureAwait(false);
            string primary = username.Contains('@') ? username.Trim() : $"{username.Trim()}@tu-berlin.de";
            string fallback = username.Contains('@') ? username.Trim()[..username.Trim().IndexOf('@')] : username.Trim();

            if (await session.TryLoginAsync(primary, password, ct).ConfigureAwait(false)) return session;
            if (!string.Equals(primary, fallback, StringComparison.OrdinalIgnoreCase))
            {
                await session.TryLoginAsync(fallback, password, ct).ConfigureAwait(false);
            }
            return session;
        }

        private static List<MailSummary> ParseFetchHeaders(List<string> lines)
        {
            List<MailSummary> result = new();
            MailSummary? current = null;
            StringBuilder buf = new();
            bool inHeader = false;

            void Flush()
            {
                if (current is null) return;
                ApplyHeaders(current, buf.ToString());
                if (string.IsNullOrWhiteSpace(current.Subject)) current.Subject = "(Kein Betreff)";
                result.Add(current);
                current = null;
                buf.Clear();
                inHeader = false;
            }

            foreach (string line in lines)
            {
                if (line.StartsWith("* ", StringComparison.Ordinal) && line.Contains("FETCH", StringComparison.OrdinalIgnoreCase))
                {
                    Flush();
                    current = new MailSummary { IsUnread = true };
                    Match uidM = Regex.Match(line, @"\bUID\s+(\d+)", RegexOptions.IgnoreCase);
                    if (uidM.Success) current.Uid = uint.Parse(uidM.Groups[1].Value, CultureInfo.InvariantCulture);
                    Match flagsM = Regex.Match(line, @"\bFLAGS\s*\(([^)]*)\)", RegexOptions.IgnoreCase);
                    if (flagsM.Success) current.IsUnread = !flagsM.Groups[1].Value.Contains(@"\Seen", StringComparison.OrdinalIgnoreCase);
                    inHeader = line.Contains("HEADER.FIELDS", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (current is not null && inHeader)
                {
                    if (line == ")") { inHeader = false; continue; }
                    buf.AppendLine(line);
                }
            }

            Flush();
            return result;
        }

        private static void ApplyHeaders(MailSummary mail, string rawHeaders)
        {
            string unfolded = Regex.Replace(rawHeaders, @"\r?\n[ \t]+", " ");
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            foreach (string line in unfolded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();

                if (name.Equals("Subject", StringComparison.OrdinalIgnoreCase)) mail.Subject = DecodeRfc2047(val);
                else if (name.Equals("From", StringComparison.OrdinalIgnoreCase)) mail.From = DecodeRfc2047(val);
                else if (name.Equals("To", StringComparison.OrdinalIgnoreCase)) mail.To = DecodeRfc2047(val);
                else if (name.Equals("Date", StringComparison.OrdinalIgnoreCase))
                {
                    if (DateTimeOffset.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset dto))
                    {
                        mail.Date = dto.ToLocalTime();
                        mail.DateText = dto.ToLocalTime().ToString("dd.MM. • HH:mm", de);
                    }
                    else mail.DateText = val;
                }
            }
        }

        private static string DecodeRfc2047(string input)
        {
            if (!input.Contains("=?", StringComparison.Ordinal)) return input;
            return Regex.Replace(input, @"=\?([^?]+)\?([BbQq])\?([^?]*)\?=", m =>
            {
                try
                {
                    Encoding enc = ResolveEncoding(m.Groups[1].Value);
                    byte[] bytes = m.Groups[2].Value.Equals("B", StringComparison.OrdinalIgnoreCase)
                        ? Convert.FromBase64String(m.Groups[3].Value)
                        : DecodeQBytes(m.Groups[3].Value);
                    return enc.GetString(bytes);
                }
                catch { return m.Value; }
            });
        }

        private static Encoding ResolveEncoding(string charset)
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding(charset); }
            catch { return Encoding.UTF8; }
        }

        private static byte[] DecodeQBytes(string input)
        {
            List<byte> bytes = new();
            for (int i = 0; i < input.Length; i++)
            {
                if (input[i] == '_') bytes.Add((byte)' ');
                else if (input[i] == '=' && i + 2 < input.Length &&
                         byte.TryParse(input.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    bytes.Add(b);
                    i += 2;
                }
                else bytes.Add((byte)input[i]);
            }
            return bytes.ToArray();
        }

        private static string DecodeQuotedPrintable(string input, Encoding encoding)
        {
            string joined = Regex.Replace(input, @"=\r?\n", string.Empty);
            List<byte> bytes = new();
            for (int i = 0; i < joined.Length; i++)
            {
                if (joined[i] == '=' && i + 2 < joined.Length &&
                    byte.TryParse(joined.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    bytes.Add(b);
                    i += 2;
                }
                else bytes.Add((byte)joined[i]);
            }
            return encoding.GetString(bytes.ToArray());
        }

        private sealed class ImapSession : IDisposable
        {
            private readonly TcpClient _tcp;
            private readonly SslStream _ssl;
            private readonly StreamReader _reader;
            private readonly StreamWriter _writer;
            private int _tagCounter;
            public bool IsAuthenticated { get; private set; }

            private ImapSession(TcpClient tcp, SslStream ssl)
            {
                _tcp = tcp;
                _ssl = ssl;
                _reader = new StreamReader(ssl, Encoding.UTF8, false, 4096, leaveOpen: true);
                _writer = new StreamWriter(ssl, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            }

            public static async Task<ImapSession> ConnectAsync(string host, int port, CancellationToken ct)
            {
                TcpClient tcp = new() { ReceiveTimeout = 15000, SendTimeout = 15000 };
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
                SslStream ssl = new(tcp.GetStream(), leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, timeoutCts.Token).ConfigureAwait(false);
                ImapSession session = new(tcp, ssl);
                await session._reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                return session;
            }

            public async Task<bool> TryLoginAsync(string user, string password, CancellationToken ct)
            {
                string tag = NextTag();
                byte[] userBytes = Encoding.UTF8.GetBytes(user);
                byte[] passBytes = Encoding.UTF8.GetBytes(password);

                await _writer.WriteLineAsync($"{tag} LOGIN {{{userBytes.Length}}}").ConfigureAwait(false);
                string? cont1 = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (cont1 is not null && cont1.StartsWith('+'))
                {
                    await _writer.WriteAsync(user).ConfigureAwait(false);
                    await _writer.WriteLineAsync($" {{{passBytes.Length}}}").ConfigureAwait(false);
                    string? cont2 = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (cont2 is not null && cont2.StartsWith('+'))
                    {
                        await _writer.WriteLineAsync(password).ConfigureAwait(false);
                        string? result = await ReadUntilTagAsync(tag, ct).ConfigureAwait(false);
                        IsAuthenticated = result is not null && result.StartsWith($"{tag} OK", StringComparison.OrdinalIgnoreCase);
                        return IsAuthenticated;
                    }
                }

                string qTag = NextTag();
                string qUser = $"\"{user.Replace(@"\", @"\\").Replace("\"", "\\\"")}\"";
                string qPass = $"\"{password.Replace(@"\", @"\\").Replace("\"", "\\\"")}\"";
                List<string> lines = await SendTaggedRawAsync(qTag, $"LOGIN {qUser} {qPass}", ct).ConfigureAwait(false);
                IsAuthenticated = lines.Any(l => l.StartsWith($"{qTag} OK", StringComparison.OrdinalIgnoreCase));
                return IsAuthenticated;
            }

            public Task<List<string>> SendCommandAsync(string command, CancellationToken ct) => SendTaggedRawAsync(NextTag(), command, ct);

            private async Task<List<string>> SendTaggedRawAsync(string tag, string command, CancellationToken ct)
            {
                List<string> lines = new();
                await _writer.WriteLineAsync($"{tag} {command}").ConfigureAwait(false);
                while (true)
                {
                    string? line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null) break;
                    lines.Add(line);
                    if (line.StartsWith($"{tag} ", StringComparison.Ordinal)) break;
                }
                return lines;
            }

            private async Task<string?> ReadUntilTagAsync(string tag, CancellationToken ct)
            {
                while (true)
                {
                    string? line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null) return null;
                    if (line.StartsWith($"{tag} ", StringComparison.Ordinal)) return line;
                }
            }

            private string NextTag() => $"A{++_tagCounter:D4}";

            public void Dispose() { _writer.Dispose(); _reader.Dispose(); _ssl.Dispose(); _tcp.Dispose(); }
        }
    }
}
