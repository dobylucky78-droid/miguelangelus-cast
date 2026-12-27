// (0.1.45) pedido de 26/12/2026: montar as cenas na placa de vídeo, como o OBS. Direct3D 11 pela biblioteca Vortice.Windows
// (MIT). Cada fonte vira uma textura (enviada uma vez por quadro, só quando a imagem muda); a cena é desenhada na placa —
// ampliar/reduzir (bilinear), caber/preencher, camadas com transparência pré-multiplicada, opacidade e moldura — e só a
// imagem pronta volta para o processador (para a live, a gravação, o NDI e os monitores da tela).
// Se a placa não abrir ou der erro, a mesa volta sozinha a montar no processador (Desenho.cs), como antes.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace MiguelAngelusCast.Motor
{
    sealed unsafe class Placa : IDisposable
    {
        public string Nome { get; private set; } = "";
        ID3D11Device dev; ID3D11DeviceContext ctx;
        ID3D11VertexShader vs; ID3D11PixelShader ps;
        ID3D11Buffer cb; ID3D11SamplerState amostra; ID3D11BlendState mistura; ID3D11RasterizerState raster;
        ID3D11Texture2D branco; ID3D11ShaderResourceView brancoSrv;

        [StructLayout(LayoutKind.Sequential)]
        struct Constantes
        {
            public Vector4 Dest;   // x0, y0, x1, y1 em coordenadas da tela (-1..1)
            public Vector4 Uv;     // u0, v0, u1, v1
            public Vector4 Cor;    // cor sólida (moldura), já pré-multiplicada
            public float Opac;     // 0..1
            public float ComAlfa;  // 1 = textura já pré-multiplicada; 0 = opaca (alfa vira 1)
            public float Solida;   // 1 = desenha só a cor
            public float Folga;
        }

        const string Hlsl = @"
cbuffer C : register(b0) { float4 Dest; float4 Uv; float4 Cor; float Opac; float ComAlfa; float Solida; float Folga; };
Texture2D T : register(t0); SamplerState S : register(s0);
struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; };
V vs(uint id : SV_VertexID) {
  float2 k = float2(id & 1, id >> 1);
  V o; o.p = float4(lerp(Dest.x, Dest.z, k.x), lerp(Dest.y, Dest.w, k.y), 0, 1);
  o.uv = float2(lerp(Uv.x, Uv.z, k.x), lerp(Uv.y, Uv.w, k.y)); return o; }
float4 ps(V i) : SV_Target {
  if (Solida > 0.5) return Cor;
  float4 c = T.Sample(S, i.uv);
  if (ComAlfa < 0.5) c.a = 1;
  return c * Opac; }";

        sealed class Tex
        {
            public ID3D11Texture2D t; public ID3D11ShaderResourceView srv; public int L, A;
            public object img; public long seq = long.MinValue;
            public void Dispose() { srv?.Dispose(); t?.Dispose(); srv = null; t = null; }
        }
        readonly Dictionary<(object dono, bool pm), Tex> texs = new Dictionary<(object, bool), Tex>();

        sealed class Alvo { public ID3D11Texture2D t; public ID3D11RenderTargetView rtv; public int L, A; }
        readonly Dictionary<(int, int), Alvo> alvos = new Dictionary<(int, int), Alvo>();

        public static Placa Abrir()
        {
            var p = new Placa();
            try { p.Criar(); return p; }
            catch (Exception e) { Registro.Erro("placa de vídeo: não abriu (a mesa monta no processador)", e); p.Dispose(); return null; }
        }

        void Criar()
        {
            var niveis = new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, niveis, out dev, out ctx).CheckError();
            using (var dxgi = dev.QueryInterface<IDXGIDevice>())
            using (var ad = dxgi.GetAdapter()) Nome = ad.Description.Description?.Trim() ?? "";
            var bvs = Compiler.Compile(Hlsl, "vs", "placa.hlsl", "vs_4_0");
            var bps = Compiler.Compile(Hlsl, "ps", "placa.hlsl", "ps_4_0");
            vs = dev.CreateVertexShader(bvs.Span);
            ps = dev.CreatePixelShader(bps.Span);
            cb = dev.CreateBuffer(new BufferDescription((uint)Unsafe.SizeOf<Constantes>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
            amostra = dev.CreateSamplerState(SamplerDescription.LinearClamp);
            var bd = new BlendDescription(Blend.One, Blend.InverseSourceAlpha);   // pré-multiplicado: c + fundo·(1 − a)
            mistura = dev.CreateBlendState(bd);
            raster = dev.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid));
            // textura 1×1 branca (para a cor sólida o shader nem lê, mas o slot fica preenchido)
            uint bp = 0xFFFFFFFF;
            branco = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, 1, 1, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                new SubresourceData((IntPtr)(&bp), 4));
            brancoSrv = dev.CreateShaderResourceView(branco);
            Registro.Info("placa de vídeo: montagem das cenas em " + Nome);
        }

        // cópia de linhas (imagens grandes em 4 pedaços, em paralelo: 8 MB de uma linha só levam ~2 ms)
        static void Copiar(byte* src, int passoS, byte* dst, int passoD, int linha, int linhas)
        {
            if ((long)linha * linhas < 1_000_000)
            {
                for (int y = 0; y < linhas; y++) Buffer.MemoryCopy(src + (long)y * passoS, dst + (long)y * passoD, linha, linha);
                return;
            }
            byte* s = src, d = dst; int partes = 4, porParte = (linhas + partes - 1) / partes;
            System.Threading.Tasks.Parallel.For(0, partes, p =>
            {
                int y0 = p * porParte, y1 = Math.Min(linhas, y0 + porParte);
                if (passoS == linha && passoD == linha) { long n = (long)linha * (y1 - y0); Buffer.MemoryCopy(s + (long)y0 * linha, d + (long)y0 * linha, n, n); }
                else for (int y = y0; y < y1; y++) Buffer.MemoryCopy(s + (long)y * passoS, d + (long)y * passoD, linha, linha);
            });
        }

        // ---------- texturas das fontes ----------
        // dono = a fonte (ou a imagem); seq = muda quando a imagem muda; pm = já pré-multiplicada (fontes com alfa)
        Tex Textura(object dono, Imagem img, long seq, bool pm)
        {
            if (!texs.TryGetValue((dono, pm), out var t)) texs[(dono, pm)] = t = new Tex();
            if (t.t == null || t.L != img.L || t.A != img.A)
            {
                t.Dispose();
                t.t = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)img.L, (uint)img.A, 1, 1, BindFlags.ShaderResource, ResourceUsage.Dynamic, CpuAccessFlags.Write));
                t.srv = dev.CreateShaderResourceView(t.t);
                t.L = img.L; t.A = img.A; t.seq = long.MinValue;
            }
            if (t.seq != seq || !ReferenceEquals(t.img, img))
            {
                var m = ctx.Map(t.t, 0, MapMode.WriteDiscard);
                int linha = img.L * 4;
                fixed (byte* s0 = img.Px)
                {
                    byte* d = (byte*)m.DataPointer;
                    Copiar(s0, linha, d, (int)m.RowPitch, linha, img.A);
                }
                ctx.Unmap(t.t, 0);
                t.seq = seq; t.img = img;
            }
            return t;
        }
        public void Esquecer(object dono)
        {
            foreach (var pm in new[] { false, true })
                if (texs.Remove((dono, pm), out var t)) t.Dispose();
        }

        // ---------- montagem ----------
        Alvo alvo;
        public void Comecar(int L, int A)
        {
            if (!alvos.TryGetValue((L, A), out alvo))
            {
                alvo = new Alvo { L = L, A = A };
                alvo.t = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)L, (uint)A, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default));
                alvo.rtv = dev.CreateRenderTargetView(alvo.t);
                alvos[(L, A)] = alvo;
            }
            ctx.OMSetRenderTargets(alvo.rtv);
            ctx.RSSetViewport(0, 0, L, A);
            ctx.RSSetState(raster);
            ctx.ClearRenderTargetView(alvo.rtv, new Color4(0, 0, 0, 1));
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            ctx.VSSetShader(vs); ctx.PSSetShader(ps);
            ctx.VSSetConstantBuffer(0, cb); ctx.PSSetConstantBuffer(0, cb);
            ctx.PSSetSampler(0, amostra);
            ctx.OMSetBlendState(mistura);
        }

        void Quad(int x0, int y0, int x1, int y1, float u0, float v0, float u1, float v1, ID3D11ShaderResourceView srv, float opac, bool alfa, Vector4? cor = null)
        {
            if (x1 <= x0 || y1 <= y0) return;
            var c = new Constantes
            {
                Dest = new Vector4(2f * x0 / alvo.L - 1, 1 - 2f * y0 / alvo.A, 2f * x1 / alvo.L - 1, 1 - 2f * y1 / alvo.A),
                Uv = new Vector4(u0, v0, u1, v1),
                Cor = cor ?? Vector4.Zero, Opac = opac, ComAlfa = alfa ? 1 : 0, Solida = cor.HasValue ? 1 : 0,
            };
            var m = ctx.Map(cb, 0, MapMode.WriteDiscard);
            Unsafe.Write((void*)m.DataPointer, c);
            ctx.Unmap(cb, 0);
            ctx.PSSetShaderResource(0, srv ?? brancoSrv);
            ctx.Draw(4, 0);
        }

        // como Desenho.AjustarEm: a imagem dentro do retângulo r (caber ou preencher), com os mesmos arredondamentos.
        // Devolve o retângulo realmente pintado (para a moldura).
        public System.Drawing.Rectangle Desenhar(object dono, Imagem img, long seq, bool pm, System.Drawing.Rectangle r, bool preencher, int opac256, bool usarAlfa)
        {
            int SW = img.L, SH = img.A;
            if (SW < 1 || SH < 1 || r.Width < 1 || r.Height < 1 || opac256 <= 0) return System.Drawing.Rectangle.Empty;
            double s = preencher ? Math.Max((double)r.Width / SW, (double)r.Height / SH) : Math.Min((double)r.Width / SW, (double)r.Height / SH);
            double dw = SW * s, dh = SH * s, ox = r.X + (r.Width - dw) / 2, oy = r.Y + (r.Height - dh) / 2;
            int x0 = Math.Max(Math.Max(0, r.X), (int)Math.Round(ox)), x1 = Math.Min(Math.Min(alvo.L, r.Right), (int)Math.Round(ox + dw));
            int y0 = Math.Max(Math.Max(0, r.Y), (int)Math.Round(oy)), y1 = Math.Min(Math.Min(alvo.A, r.Bottom), (int)Math.Round(oy + dh));
            if (x1 <= x0 || y1 <= y0) return System.Drawing.Rectangle.Empty;
            var t = Textura(dono, img, seq, pm);
            Quad(x0, y0, x1, y1, (float)((x0 - ox) / dw), (float)((y0 - oy) / dh), (float)((x1 - ox) / dw), (float)((y1 - oy) / dh),
                t.srv, Math.Min(256, opac256) / 256f, usarAlfa);
            return new System.Drawing.Rectangle(x0, y0, x1 - x0, y1 - y0);
        }

        // como Desenho.Moldura: faixa clara de t pixels em volta de r
        public void Moldura(System.Drawing.Rectangle r, int t)
        {
            var cor = new Vector4(0xF2 / 255f, 0xF2 / 255f, 0xF2 / 255f, 1);
            int x0 = Math.Max(0, r.X - t), x1 = Math.Min(alvo.L, r.Right + t), y0 = Math.Max(0, r.Y - t), y1 = Math.Min(alvo.A, r.Bottom + t);
            Quad(x0, y0, x1, Math.Max(y0, r.Y), 0, 0, 1, 1, null, 1, true, cor);
            Quad(x0, Math.Min(y1, r.Bottom), x1, y1, 0, 0, 1, 1, null, 1, true, cor);
            Quad(x0, Math.Max(y0, r.Y), Math.Max(x0, r.X), Math.Min(y1, r.Bottom), 0, 0, 1, 1, null, 1, true, cor);
            Quad(Math.Min(x1, r.Right), Math.Max(y0, r.Y), x1, Math.Min(y1, r.Bottom), 0, 0, 1, 1, null, 1, true, cor);
        }

        // a imagem pronta volta para o processador (BGRA, alfa 255). Como no OBS, a leitura vem com um quadro de atraso:
        // a cópia deste quadro vai para uma área de leitura e lê-se a do quadro anterior (que a placa já terminou), em vez
        // de parar tudo esperando a placa. Cada "consumidor" (o programa, a prévia, cada miniatura…) tem as suas duas áreas.
        sealed class Leitura { public ID3D11Texture2D[] t = new ID3D11Texture2D[2]; public bool[] cheia = new bool[2]; public int n; public long ultimo = long.MinValue; }
        public long Quadro;   // nº do quadro da mesa (para saber se a leitura anterior ainda é recente)
        readonly Dictionary<(object, int, int), Leitura> leituras = new Dictionary<(object, int, int), Leitura>();
        public void Terminar(Imagem destino, object consumidor)
        {
            destino.Garantir(alvo.L, alvo.A);
            if (!leituras.TryGetValue((consumidor, alvo.L, alvo.A), out var r))
            {
                r = new Leitura();
                for (int k = 0; k < 2; k++)
                    r.t[k] = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)alvo.L, (uint)alvo.A, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
                leituras[(consumidor, alvo.L, alvo.A)] = r;
            }
            int i = r.n & 1, j = i ^ 1;
            ctx.CopyResource(r.t[i], alvo.t); r.cheia[i] = true;
            ctx.Flush();
            // a anterior só serve se for de até 3 quadros atrás (o programa e a prévia); uma cena que volta depois de um tempo
            // (entrando numa transição, miniatura) espera a sua, para não aparecer um quadro velho
            bool recente = r.cheia[j] && Quadro - r.ultimo <= 3;
            var ler = recente ? r.t[j] : r.t[i];
            r.n++; r.ultimo = Quadro;
            var m = ctx.Map(ler, 0, MapMode.Read);
            try
            {
                int linha = alvo.L * 4;
                fixed (byte* d0 = destino.Px)
                {
                    byte* s = (byte*)m.DataPointer;
                    Copiar(s, (int)m.RowPitch, d0, linha, linha, alvo.A);
                }
            }
            finally { ctx.Unmap(ler, 0); }
            destino.TemAlfa = false;
        }
        public void EsquecerConsumidor(object consumidor)
        {
            foreach (var k in new List<(object, int, int)>(leituras.Keys))
                if (ReferenceEquals(k.Item1, consumidor)) { foreach (var x in leituras[k].t) x?.Dispose(); leituras.Remove(k); }
        }
        public void Dispose()
        {
            foreach (var t in texs.Values) t.Dispose();
            texs.Clear();
            foreach (var a in alvos.Values) { a.rtv?.Dispose(); a.t?.Dispose(); }
            foreach (var r in leituras.Values) foreach (var x in r.t) x?.Dispose();
            leituras.Clear();
            alvos.Clear();
            brancoSrv?.Dispose(); branco?.Dispose(); raster?.Dispose(); mistura?.Dispose(); amostra?.Dispose(); cb?.Dispose();
            ps?.Dispose(); vs?.Dispose();
            ctx?.ClearState(); ctx?.Dispose(); dev?.Dispose();
        }
    }
}
