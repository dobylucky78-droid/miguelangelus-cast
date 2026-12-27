// (0.1.37) Fôlego: vigia o processador enquanto o Cast está no ar (live, gravação, momento à parte ou saída NDI com
// alguém recebendo). Missa de 20/12/2026 na igreja (i3-10100F): o computador ficou em 96%, o Cast sozinho em 55–73%,
// e o som da live fritou e depois sumiu. Agora:
//  • 5 s seguidos no limite (processador ≥ 90%, a mesa abaixo de 85% dos quadros ou o codificador abaixo do tempo real)
//    → ALÍVIO: a prévia e as miniaturas param, o monitor do programa vai a 7 q/s e a câmera que segue analisa 3×/s.
//    O que sai (live/gravação/NDI) não muda. Volta ao normal depois de 30 s com o processador abaixo de 75%.
//  • alarme do som: 3 ou mais faltas de som em 10 s → aviso na tela (no máximo 1 por minuto).
//  • desempenho-AAAA-MM-DD.csv na pasta registro: uma linha por segundo enquanto está no ar (só números), para
//    descobrir depois o que pesou. Arquivos com mais de 30 dias são apagados.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MiguelAngelusCast.Motor
{
    public sealed class Folego : IDisposable
    {
        [DllImport("kernel32")] static extern bool GetSystemTimes(out long ocioso, out long kernel, out long usuario);
        long o0, k0, u0; TimeSpan cast0; readonly Stopwatch relCast = Stopwatch.StartNew(); double tCast0;
        readonly Process eu = Process.GetCurrentProcess();
        public double CpuTotal { get; private set; } = double.NaN;
        public double CpuCast { get; private set; } = double.NaN;
        public bool Aliviando { get; private set; }
        public string Motivo { get; private set; } = "";
        int apertos, folgas;
        readonly Queue<(long t, int f)> faltas = new Queue<(long, int)>();
        DateTime proxAvisoSom;
        StreamWriter csv; string diaCsv; int linhas;
        static readonly CultureInfo I = CultureInfo.InvariantCulture;

        public Folego() { Medir(); }

        void Medir()
        {
            if (GetSystemTimes(out long o, out long k, out long u))
            {
                long dO = o - o0, dT = (k - k0) + (u - u0);
                if (o0 != 0 && dT > 0) CpuTotal = Math.Round(100.0 * (dT - dO) / dT, 1);
                o0 = o; k0 = k; u0 = u;
            }
            try
            {
                eu.Refresh(); var c = eu.TotalProcessorTime; double t = relCast.Elapsed.TotalSeconds;
                if (tCast0 > 0 && t > tCast0) CpuCast = Math.Round((c - cast0).TotalSeconds / (t - tCast0) / Environment.ProcessorCount * 100, 1);
                cast0 = c; tCast0 = t;
            }
            catch { }
        }

        // chamado a cada segundo pela tela; devolve os avisos para mostrar
        public List<string> Tick(bool ocupado, Mesa mesa, Transmissor saida, Som som, NdiSaida ndi)
        {
            var avisos = new List<string>();
            Medir();
            int qps = Math.Max(1, mesa.Cfg.Qps);
            bool mesaLenta = mesa.QpsReal > 0 && mesa.QpsReal < qps * 0.85;
            // (0.1.47) 27/12: o alívio ligava ~4 s depois de cada troca de qualidade, porque a velocidade do FFmpeg começa
            // abaixo de 1× na partida. Nos primeiros 15 s do codificador a velocidade não conta.
            bool codLento = saida.Codificando && saida.SegundosCod >= 15 && saida.VelocidadeCod > 0 && saida.VelocidadeCod < 0.9;
            bool cpuAlta = !double.IsNaN(CpuTotal) && CpuTotal >= 90;
            bool aperto = cpuAlta || mesaLenta || codLento;
            bool folga = !aperto && (double.IsNaN(CpuTotal) || CpuTotal < 75);
            apertos = ocupado && aperto ? apertos + 1 : 0;
            folgas = folga ? folgas + 1 : 0;

            if (!Aliviando && apertos >= 5)
            {
                Motivo = cpuAlta ? $"processador em {CpuTotal:0}%" : mesaLenta ? $"a mesa fazendo só {mesa.QpsReal:0} de {qps} quadros por segundo" : $"o codificador a {saida.VelocidadeCod:0.00}× o tempo real";
                Ligar(true, mesa);
                Registro.Info($"fôlego: ALÍVIO ligado ({Motivo}; Cast {CpuCast:0}%) — prévia e miniaturas paradas, câmera que segue mais devagar");
                avisos.Add($"⚠ O computador está no limite ({Motivo}). Para proteger o som e a imagem do ar, o Cast pausou a prévia e as miniaturas e deixou a câmera que segue mais lenta. Volta sozinho quando folgar.");
            }
            else if (Aliviando && (!ocupado || folgas >= 30))
            {
                Ligar(false, mesa);
                Registro.Info($"fôlego: alívio desligado ({(ocupado ? $"processador em {CpuTotal:0}% há 30 s" : "saiu do ar")})");
                if (ocupado) avisos.Add("✓ O computador folgou: a prévia e as miniaturas voltaram.");
            }

            // alarme do som: faltas de som (buracos) na transmissão
            long agora = Environment.TickCount64;
            faltas.Enqueue((agora, som.Faltas));
            while (faltas.Count > 0 && agora - faltas.Peek().t > 10000) faltas.Dequeue();
            int novas = som.Faltas - faltas.Peek().f;
            if (ocupado && saida.Codificando && novas >= 3 && DateTime.Now >= proxAvisoSom)
            {
                proxAvisoSom = DateTime.Now.AddSeconds(60);
                Registro.Info($"fôlego: ALARME DO SOM — {novas} faltas em 10 s (processador {CpuTotal:0}%, Cast {CpuCast:0}%)");
                avisos.Add($"🔊⚠ O som da transmissão está falhando ({novas} buracos em 10 s)" + (CpuTotal >= 85 ? $" — o processador está em {CpuTotal:0}%: feche o que não for preciso." : ". Confira o cabo USB da mesa e a Aux da live."));
            }

            if (ocupado) Gravar(mesa, saida, som, ndi);
            else if (csv != null && linhas > 0) { try { csv.Flush(); } catch { } }
            return avisos;
        }

        void Ligar(bool on, Mesa mesa)
        {
            Aliviando = on; mesa.Aliviar = on; Rastreio.Rastreador.Folga = on;
            if (!on) { Motivo = ""; apertos = folgas = 0; }
        }

        void Gravar(Mesa mesa, Transmissor saida, Som som, NdiSaida ndi)
        {
            try
            {
                var dia = DateTime.Now.ToString("yyyy-MM-dd");
                if (csv == null || dia != diaCsv)
                {
                    csv?.Dispose();
                    var pasta = Path.Combine(Program.PastaDados, "registro"); Directory.CreateDirectory(pasta);
                    var arq = Path.Combine(pasta, "desempenho-" + dia + ".csv");
                    bool novo = !File.Exists(arq);
                    csv = new StreamWriter(new FileStream(arq, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(novo));
                    if (novo) csv.WriteLine("hora;cpu_total;cpu_cast;mesa_qps;mesa_ms;mesa_atrasos;cod_velocidade;kbps;ao_vivo;gravando;momento;ndi_recebendo;ndi_enviados;ndi_descartados;som_faltas;som_descartes;som_ms_sem_entrada;som_reaberturas;cod_reinicios_som;alivio;som_saida_amostras;som_saida_espera_max_ms;rede_kbps_enviado;rede_fila_kb;som_anel_ms;som_deriva_pct;som_taxa_medida");
                    diaCsv = dia;
                    foreach (var f in Directory.GetFiles(pasta, "desempenho-*.csv"))
                        try { if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-30)) File.Delete(f); } catch { }
                }
                string F(double d) => double.IsNaN(d) ? "" : d.ToString("0.#", I);
                var rede = saida.EnvioRede();
                csv.WriteLine(string.Join(";", DateTime.Now.ToString("HH:mm:ss"), F(CpuTotal), F(CpuCast), F(mesa.QpsReal), F(mesa.MsQuadro), mesa.Atrasos,
                    saida.Codificando ? F(saida.VelocidadeCod) : "", saida.Cfg.Kbps, saida.AoVivo ? 1 : 0, saida.Gravando ? 1 : 0, saida.ParteNome != null ? 1 : 0,
                    ndi?.Conexoes ?? 0, ndi?.Enviados ?? 0, ndi?.Descartados ?? 0, som.Faltas, som.Descartes, Math.Min(som.MsSemSom, 999999), som.Reaberturas, saida.ReiniciosDoSom, Aliviando ? 1 : 0,
                    // (0.1.46) a saída do som: amostras por canal entregues no último segundo (esperado 48000) e a maior espera na escrita
                    Interlocked.Exchange(ref saida.AudioBlocos, 0) * (Som.Taxa / 100), Interlocked.Exchange(ref saida.AudioEsperaMaxMs, 0), rede.kbps, rede.filaKB, F(som.AnelMs), som.DerivaPct.ToString("0.###", I), som.TaxaMedida));
                if (++linhas % 10 == 0) csv.Flush();
                // (0.1.46) Missa de 27/12/2026: o PC foi a 100% e não dava para saber quem gastou o resto. Acima de 90%, no máximo a
                // cada 30 s, anota no registro os 5 programas que mais gastaram no segundo seguinte.
                if (CpuTotal >= 90 && DateTime.Now >= proxTop) { proxTop = DateTime.Now.AddSeconds(30); _ = System.Threading.Tasks.Task.Run(AnotarTop5); }
            }
            catch (Exception e) { Registro.Erro("desempenho.csv", e); try { csv?.Dispose(); } catch { } csv = null; }
        }
        DateTime proxTop;
        static void AnotarTop5()
        {
            try
            {
                static System.Collections.Generic.Dictionary<int, (string nome, TimeSpan t)> Foto()
                {
                    var d = new System.Collections.Generic.Dictionary<int, (string, TimeSpan)>();
                    foreach (var p in System.Diagnostics.Process.GetProcesses())
                        using (p) try { d[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { }
                    return d;
                }
                var a = Foto(); var rel = System.Diagnostics.Stopwatch.StartNew();
                System.Threading.Thread.Sleep(1000);
                var b = Foto(); double ms = rel.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
                var top = b.Where(kv => a.ContainsKey(kv.Key))
                           .Select(kv => (kv.Value.nome, pct: (kv.Value.t - a[kv.Key].t).TotalMilliseconds * 100 / ms))
                           .GroupBy(x => x.nome).Select(gr => (nome: gr.Key, pct: gr.Sum(x => x.pct)))
                           .OrderByDescending(x => x.pct).Take(5);
                Registro.Info("processador acima de 90%: " + string.Join(", ", top.Select(x => $"{x.nome} {x.pct:0}%")));
            }
            catch { }
        }

        public void Dispose() { try { csv?.Dispose(); } catch { } csv = null; }
    }
}
