// (0.1.26, backlog 20.1) 🎧 Ouvir a transmissão neste computador: toca numa saída do Windows (fone, caixinha ou a
// saída que o acesso remoto repassa) exatamente o som que vai para a live/gravação — mesa + vídeos + entradas extras,
// depois do nivelador, do mudo e do abaixar com vídeo. Fora do ar, o próprio retorno puxa o som (mesma mistura).
// Nasce DESLIGADO a cada abertura do Cast: com as caixas da igreja ligadas no computador, o som volta pelos microfones
// (microfonia/eco). A saída escolhida e o volume ficam guardados em som.json.
using System;
using System.Diagnostics;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MiguelAngelusCast.Motor
{
    public sealed class Fone : IDisposable
    {
        readonly Som som;
        readonly object trava = new object();
        WasapiOut saida; BufferedWaveProvider buf;
        byte[] bytes = new byte[0];
        float ganho = 1f;
        public bool Ligado { get; private set; }
        public string Estado { get; private set; } = "desligado";
        public string NomeSaida { get; private set; } = "";

        public Fone(Som som) { this.som = som; }

        // saídas do Windows (para escolher onde ouvir)
        public static System.Collections.Generic.List<DispositivoSom> Saidas()
        {
            var l = new System.Collections.Generic.List<DispositivoSom>();
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    l.Add(new DispositivoSom { id = d.ID, nome = d.FriendlyName, grupo = "Saídas", canais = 2 });
            }
            catch (Exception e) { Registro.Erro("listar saídas de som", e); }
            return l;
        }

        public void Volume(double db) => ganho = (float)Math.Pow(10, Math.Clamp(db, -40, 6) / 20);

        // liga (ou religa na outra saída) / desliga
        public string Ligar(bool ligar, string idSaida, double volumeDb)
        {
            Desligar();
            Volume(volumeDb);
            if (!ligar) { Estado = "desligado"; return null; }
            try
            {
                using var en = new MMDeviceEnumerator();
                var dev = string.IsNullOrEmpty(idSaida) ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : en.GetDevice(idSaida);
                // a entrada do Cast é o "som do computador" desta mesma saída: o som voltaria para dentro dele mesmo
                var entrada = som.Cfg.Dispositivo ?? "";
                if (entrada == "loop:" + dev.ID) { Estado = "desligado"; return "A entrada de som do Cast é o \"som do computador\" desta mesma saída: o retorno voltaria para dentro da transmissão (eco). Escolha outra saída para ouvir."; }
                NomeSaida = dev.FriendlyName;
                buf = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(Som.Taxa, 2)) { BufferDuration = TimeSpan.FromMilliseconds(600), DiscardOnBufferOverflow = true, ReadFully = true };
                saida = new WasapiOut(dev, AudioClientShareMode.Shared, true, 60);
                saida.Init(buf);
                saida.Play();
                Ligado = true; Estado = "tocando em " + NomeSaida;
                som.Retorno += Receber; som.OuvinteRetorno(true);
                Registro.Info("🎧 ouvir a transmissão: ligado em " + NomeSaida);
                return null;
            }
            catch (Exception e)
            {
                Desligar(); Estado = "não abriu: " + e.Message; Registro.Erro("ouvir a transmissão", e);
                return "Não deu para tocar nesta saída: " + e.Message;
            }
        }

        // chamado pelo Som a cada bloco que sai (no ar: o que vai para a live; fora do ar: a mesma mistura)
        public void Receber(float[] s, int n)
        {
            if (!Ligado) return;
            lock (trava)
            {
                var b = buf; if (b == null) return;
                if (bytes.Length < n * 4) bytes = new byte[n * 4];
                float g = ganho;
                for (int i = 0; i < n; i++)
                {
                    float v = s[i] * g; if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                    BitConverter.TryWriteBytes(new Span<byte>(bytes, i * 4, 4), v);
                }
                // atrasou demais (mais de 300 ms guardados): joga fora, para o retorno não ficar "atrás" da igreja
                if (b.BufferedDuration.TotalMilliseconds > 300) b.ClearBuffer();
                b.AddSamples(bytes, 0, n * 4);
            }
        }

        void Desligar()
        {
            bool estava = Ligado; Ligado = false;
            if (estava) { som.Retorno -= Receber; som.OuvinteRetorno(false); }
            lock (trava)
            {
                try { saida?.Stop(); } catch { }
                try { saida?.Dispose(); } catch { }
                saida = null; buf = null;
            }
            if (estava) Registro.Info("🎧 ouvir a transmissão: desligado");
        }

        public void Dispose() => Desligar();
    }
}
