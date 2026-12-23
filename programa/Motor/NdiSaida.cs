// (0.1.37) Saída NDI: a imagem do PROGRAMA do Cast sai como uma fonte NDI ("<computador> (MiguelAngelus Cast)"), para
// o OBS receber (fonte "NDI Source" do plugin DistroAV) e transmitir. Pedido do usuário em 20/12/2026, depois da Missa
// em que o som da live do Cast falhou e o OBS salvou: o OBS pega o som direto da mesa e transmite; o Cast faz as cenas.
// Só imagem (o som vai da mesa para o OBS). Usa o NDI Runtime instalado (o mesmo da recepção).
// A linha da mesa só copia o quadro (memcpy); a compressão do NDI roda numa linha própria, que descarta quadros se atrasar.
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MiguelAngelusCast.Motor
{
    public sealed class NdiSaida : IDisposable
    {
        const string Dll = "Processing.NDI.Lib.x64.dll";
        [StructLayout(LayoutKind.Sequential)]
        struct SendCreate { public IntPtr nome; public IntPtr grupos; [MarshalAs(UnmanagedType.U1)] public bool relogioVideo; [MarshalAs(UnmanagedType.U1)] public bool relogioAudio; }
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr NDIlib_send_create(ref SendCreate c);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void NDIlib_send_destroy(IntPtr s);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void NDIlib_send_send_video_v2(IntPtr s, ref Ndi.QuadroVideo v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int NDIlib_send_get_no_connections(IntPtr s, uint esperaMs);
        [StructLayout(LayoutKind.Sequential)]
        struct QuadroAudio { public int taxa, canais, amostras; public long timecode; public IntPtr dados; public int bytesPorCanal; public IntPtr metadados; public long timestamp; }
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void NDIlib_send_send_audio_v2(IntPtr s, ref QuadroAudio a);

        public const string Nome = "MiguelAngelus Cast";
        readonly Mesa mesa; readonly Som som;
        volatile IntPtr envio;                      // o "send" do NDI, enquanto ligado
        float[] planar = Array.Empty<float>();
        readonly object trava = new object();
        byte[] pronto = Array.Empty<byte>(), enviando = Array.Empty<byte>(); int w, h; bool novo;
        readonly AutoResetEvent chegou = new AutoResetEvent(false);
        Thread laco; volatile bool rodando;
        public volatile string Estado = "desligada";
        public int Conexoes { get; private set; }
        public long Enviados, Descartados;

        public NdiSaida(Mesa mesa, Som som) { this.mesa = mesa; this.som = som; }
        // (0.1.40, backlog 30) com o som da mesa: para o Meet/Teams pelo NDI Webcam (lá não há outra entrada da mesa).
        // Para o OBS continua sem a mesa (ela entra direto no OBS; com as duas, o som dobraria). Com a mesa vai tudo MENOS o "som do
        // computador" (mix-minus): é por ele que a reunião entra no Cast, e ela não pode ouvir a si mesma de volta.
        bool comMesa, assinadoMesa;
        public bool ComMesa { get => comMesa; set { if (value == comMesa) return; if (rodando && som != null) { Assinar(false); comMesa = value; Assinar(true); } else comMesa = value; Registro.Info("saída NDI: " + (value ? "com o som da mesa" : "sem o som da mesa")); } }
        void Assinar(bool on)
        {
            if (on) { assinadoMesa = comMesa; if (comMesa) som.SaiuSemComputador += ReceberSom; else som.SaiuSemMesa += ReceberSom; }
            else { if (assinadoMesa) som.SaiuSemComputador -= ReceberSom; else som.SaiuSemMesa -= ReceberSom; }
        }
        public bool Ligada => rodando;

        public void Ligar(bool on)
        {
            if (on == rodando) return;
            if (on)
            {
                rodando = true; Enviados = Descartados = 0; Estado = "iniciando o NDI…";
                laco = new Thread(Rodar) { IsBackground = true, Name = "ndi saida" }; laco.Start();
                mesa.QuadroDeSaida += Receber;
                // som dos vídeos/entradas extras: a "bomba" do Som mantém a mistura andando mesmo sem live nem gravação
                if (som != null) { Assinar(true); som.Ouvinte(true); }
            }
            else
            {
                if (som != null) { Assinar(false); som.Ouvinte(false); }
                mesa.QuadroDeSaida -= Receber;
                rodando = false; chegou.Set(); laco?.Join(2000); laco = null;
                Estado = "desligada"; Conexoes = 0;
                Registro.Info("saída NDI desligada");
            }
        }

        // chamado pela linha da mesa a cada quadro do programa: só copia
        void Receber(Imagem pg)
        {
            if (!rodando || pg.Px.Length == 0) return;
            lock (trava)
            {
                if (novo) Descartados++;                         // a anterior nem foi enviada: a compressão atrasou
                if (pronto.Length != pg.Px.Length) pronto = new byte[pg.Px.Length];
                Buffer.BlockCopy(pg.Px, 0, pronto, 0, pg.Px.Length);
                w = pg.L; h = pg.A; novo = true;
            }
            chegou.Set();
        }

        // blocos de 10 ms (48 kHz estéreo intercalado) vindos do Som: o NDI quer cada canal inteiro, um depois do outro
        readonly object travaSom = new object();
        void ReceberSom(float[] s, int n)
        {
            lock (travaSom)
            {
                var e = envio; if (e == IntPtr.Zero || Conexoes == 0) return;
                int q = n / 2;
                if (planar.Length < n) planar = new float[n];
                for (int i = 0; i < q; i++) { planar[i] = s[i * 2]; planar[q + i] = s[i * 2 + 1]; }
                var g = GCHandle.Alloc(planar, GCHandleType.Pinned);
                try
                {
                    var a = new QuadroAudio { taxa = Som.Taxa, canais = 2, amostras = q, timecode = long.MaxValue, dados = g.AddrOfPinnedObject(), bytesPorCanal = q * 4 };
                    NDIlib_send_send_audio_v2(e, ref a);
                }
                finally { g.Free(); }
            }
        }

        void Rodar()
        {
            IntPtr s = IntPtr.Zero, nome = IntPtr.Zero;
            try
            {
                if (!Ndi.IniciarAoFundo().Result) { Estado = Ndi.Erro ?? "o NDI não iniciou neste computador"; rodando = false; return; }
                nome = Marshal.StringToCoTaskMemUTF8(Nome);
                var c = new SendCreate { nome = nome, relogioVideo = true, relogioAudio = false };   // o NDI segura no ritmo dos quadros
                s = NDIlib_send_create(ref c);
                if (s == IntPtr.Zero) { Estado = "o NDI não criou a saída"; rodando = false; return; }
                envio = s;
                Estado = "ligada"; Registro.Info($"saída NDI ligada: \"{Environment.MachineName} ({Nome})\"");
                var rel = System.Diagnostics.Stopwatch.StartNew();
                while (rodando)
                {
                    if (!chegou.WaitOne(500)) { AtualizarConexoes(s, rel); continue; }
                    int lw, lh;
                    lock (trava)
                    {
                        if (!novo) continue;
                        (pronto, enviando) = (enviando.Length == pronto.Length ? enviando : new byte[pronto.Length], pronto);
                        lw = w; lh = h; novo = false;
                    }
                    var g = GCHandle.Alloc(enviando, GCHandleType.Pinned);
                    try
                    {
                        int qps = Math.Max(1, mesa.Cfg.Qps);
                        var q = new Ndi.QuadroVideo
                        {
                            largura = lw, altura = lh, fourCC = 0x58524742 /* BGRX: sem transparência */, taxaN = qps * 1000, taxaD = 1000,
                            proporcao = (float)lw / lh, formato = 1 /* progressivo */, timecode = long.MaxValue /* o NDI gera */,
                            dados = g.AddrOfPinnedObject(), bytesPorLinha = lw * 4,
                        };
                        NDIlib_send_send_video_v2(s, ref q);
                        Enviados++;
                    }
                    finally { g.Free(); }
                    AtualizarConexoes(s, rel);
                }
            }
            catch (Exception e) { Estado = "erro: " + e.Message; Registro.Erro("saída NDI", e); rodando = false; }
            finally
            {
                lock (travaSom) envio = IntPtr.Zero;
                if (s != IntPtr.Zero) NDIlib_send_destroy(s);
                if (nome != IntPtr.Zero) Marshal.FreeCoTaskMem(nome);
            }
        }

        long ultimaConsulta = -10000;
        void AtualizarConexoes(IntPtr s, System.Diagnostics.Stopwatch rel)
        {
            if (rel.ElapsedMilliseconds - ultimaConsulta < 2000) return;
            ultimaConsulta = rel.ElapsedMilliseconds;
            int n = NDIlib_send_get_no_connections(s, 0);
            if (n != Conexoes) Registro.Info($"saída NDI: {n} {(n == 1 ? "programa recebendo" : "programas recebendo")}");
            Conexoes = n;
            Estado = n > 0 ? $"ligada — {n} {(n == 1 ? "programa recebendo" : "programas recebendo")} (ex.: o OBS)" : "ligada — ninguém recebendo ainda";
        }

        public void Dispose() => Ligar(false);
    }
}
