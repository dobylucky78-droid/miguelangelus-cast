// (MAT-0038) FFmpeg compatível para placas NVIDIA que já estão no último driver.
// O FFmpeg do Cast pede o driver 610 (NVENC API 13.1); as GeForce GTX 10xx/9xx (Pascal/Maxwell) param no 582.xx (API 13.0)
// e nunca vão chegar lá. Para elas, e só quando o Cast vê isso, oferece baixar o FFmpeg 8.1 (LGPL, driver 570) — zip fixo,
// anexo de uma pré-release do Cast no GitHub, com SHA-256 conferido. Ele fica nos dados do Cast (não na pasta do programa)
// e é usado SÓ pelo codificador da live/gravação com a NVIDIA; cortes, vertical, retransmissores etc. seguem no FFmpeg do Cast.
// Pergunta antes de baixar (Ajustes › Transmissão). Nada é baixado sozinho.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace MiguelAngelusCast.Motor
{
    public static class FfmpegCompat
    {
        const string UrlGitHub = "https://github.com/dobylucky78-droid/miguelangelus-cast/releases/download/ffmpeg-compat-8.1/ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip";
        // só em teste (cópia com CAST_DADOS): CAST_COMPAT_URL aponta para um servidor local e CAST_COMPAT_OFERECER=1 finge a placa antiga
        static readonly bool teste = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAST_DADOS"));
        public static string Url => teste && Environment.GetEnvironmentVariable("CAST_COMPAT_URL") is string u && u != "" ? u : UrlGitHub;
        static bool FingirAntiga => teste && Environment.GetEnvironmentVariable("CAST_COMPAT_OFERECER") == "1";
        public const string Sha256 = "05B4F963B704199DC156A5E901F2B67ECE08B54555E9ABE588D81F7B6AD0E536";
        public const long Bytes = 81_588_972;
        public static int MB => (int)Math.Round(Bytes / 1048576.0);
        public static string Pasta => Path.Combine(Program.PastaDados, "ffmpeg-compat");
        public static string Exe => Path.Combine(Pasta, "ffmpeg.exe");
        public static bool Tem => File.Exists(Exe);

        public static volatile string Estado = "";
        public static bool Baixando => baixando;
        static volatile bool baixando;
        static Task tarefa;

        // ---------- a placa NVIDIA deste computador (pelo registro do Windows, sem WMI) ----------
        public sealed class Placa { public string Nome = "", Driver = ""; public bool Antiga; }
        static Placa placa; static bool placaLida;
        public static Placa PlacaNvidia()
        {
            if (placaLida) return placa;
            placaLida = true;
            try
            {
                using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                foreach (var n in cls?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    if (!Regex.IsMatch(n, @"^\d{4}$")) continue;
                    try
                    {
                        using var k = cls.OpenSubKey(n);
                        var nome = k?.GetValue("DriverDesc") as string ?? "";
                        if (!nome.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) continue;
                        var v = (k.GetValue("DriverVersion") as string ?? "").Replace(".", "");
                        // 32.0.15.8278 → os 5 últimos dígitos são a versão da NVIDIA: 582.78
                        var drv = v.Length >= 5 ? v[^5..^2] + "." + v[^2..] : "";
                        placa = new Placa { Nome = nome.Trim(), Driver = drv, Antiga = Antiga(nome) };
                        break;
                    }
                    catch { }
                }
            }
            catch (Exception e) { Registro.Erro("ler a placa de vídeo", e); }
            return placa;
        }
        // Maxwell/Pascal (e mais velhas): a NVIDIA parou de lançar driver novo para elas no ramo 58x
        static bool Antiga(string nome) =>
            Regex.IsMatch(nome, @"\bGTX\s*(7\d\d|9\d\d|10\d\d|TITAN)|\bGT\s*\d{3,4}\b|\bTITAN\s*(X|Xp|V)\b|\bQuadro\s*[KMP]\d|\bMX\s*\d{3}\b|\bTesla\b", RegexOptions.IgnoreCase);

        // o FFmpeg do Cast recusou a NVIDIA por versão do driver, e a placa não tem driver mais novo → vale oferecer o compatível
        public static bool Oferecer => !Tem && (FingirAntiga || Transmissor.NvencPorDriver && (PlacaNvidia()?.Antiga ?? false));

        public static string Resumo()
        {
            var p = FingirAntiga ? new Placa { Nome = "NVIDIA GeForce GTX 1050 Ti (teste)", Driver = "582.78", Antiga = true } : PlacaNvidia();
            if (p == null) return "";
            if (Tem) return Transmissor.NvencCompat ? $"✔ {p.Nome}: usando o codificador compatível (FFmpeg 8.1)" : $"codificador compatível baixado ({p.Nome})";
            if (Oferecer) return $"{p.Nome} (driver {p.Driver}) já está no último driver que a NVIDIA lança para ela, e o FFmpeg do Cast pede o 610. Dá para baixar um codificador compatível ({MB} MB).";
            return "";
        }

        // ---------- baixar (só quando a pessoa confirma) ----------
        public static void Baixar(Action mudou, Action pronto)
        {
            if (Baixando) return;
            baixando = true;
            tarefa = Task.Run(async () =>
            {
                var tmp = Path.Combine(Program.PastaDados, "ffmpeg-compat.zip.parcial");
                var nova = Pasta + ".novo";
                try
                {
                    Directory.CreateDirectory(Program.PastaDados);
                    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("MiguelAngelusCast");
                    Estado = "baixando o codificador compatível…"; mudou?.Invoke();
                    using (var r = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        r.EnsureSuccessStatusCode();
                        long total = r.Content.Headers.ContentLength ?? Bytes, lido = 0; var ult = DateTime.MinValue;
                        using var ent = await r.Content.ReadAsStreamAsync();
                        using var sai = File.Create(tmp);
                        var buf = new byte[1 << 16]; int n;
                        while ((n = await ent.ReadAsync(buf)) > 0)
                        {
                            await sai.WriteAsync(buf.AsMemory(0, n)); lido += n;
                            if ((DateTime.Now - ult).TotalSeconds > 1) { ult = DateTime.Now; Estado = $"baixando o codificador compatível… {lido / 1048576} de {total / 1048576} MB"; mudou?.Invoke(); }
                        }
                    }
                    Estado = "conferindo o arquivo…"; mudou?.Invoke();
                    string sha;
                    using (var f = File.OpenRead(tmp)) sha = Convert.ToHexString(SHA256.HashData(f));
                    if (!sha.Equals(Sha256, StringComparison.OrdinalIgnoreCase)) throw new Exception("o arquivo baixado não confere (SHA-256 diferente) — não foi usado");
                    // só a pasta bin (ffmpeg.exe + DLLs) e a licença
                    if (Directory.Exists(nova)) Directory.Delete(nova, true);
                    Directory.CreateDirectory(nova);
                    using (var zip = ZipFile.OpenRead(tmp))
                        foreach (var e in zip.Entries.Where(e => e.Name != "" && (e.FullName.Contains("/bin/") && (e.Name == "ffmpeg.exe" || e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) || e.Name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase))))
                        {
                            if (e.Name.Contains("..") || e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                            e.ExtractToFile(Path.Combine(nova, e.Name), true);
                        }
                    if (!File.Exists(Path.Combine(nova, "ffmpeg.exe"))) throw new Exception("o pacote não tem o ffmpeg.exe");
                    if (Directory.Exists(Pasta)) Directory.Delete(Pasta, true);
                    Directory.Move(nova, Pasta);
                    Registro.Info($"codificador compatível baixado e conferido: {Exe}");
                    baixando = false; Estado = "✔ codificador compatível pronto — testando a NVIDIA…"; mudou?.Invoke();
                    pronto?.Invoke();
                }
                catch (Exception e)
                {
                    try { if (Directory.Exists(nova)) Directory.Delete(nova, true); } catch { }
                    baixando = false; Estado = "não deu para baixar o codificador compatível: " + e.Message; Registro.Erro("baixar FFmpeg compatível", e);
                    mudou?.Invoke();
                }
                finally { baixando = false; try { File.Delete(tmp); } catch { } }
            });
        }
    }
}
