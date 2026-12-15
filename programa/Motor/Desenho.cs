// Operações de imagem do motor: ajustar uma fonte ao quadro (caber/preencher), misturar (esmaecer),
// virar página e reduzir para os monitores da tela. Tudo em BGRA, em paralelo por linhas.
using System;
using System.Threading.Tasks;

namespace MiguelAngelusCast.Motor
{
    static unsafe class Desenho
    {
        // BGRA -> YUV 4:2:0 (I420), BT.709 faixa limitada (16-235), o que as plataformas esperam. Cor = média de 2x2.
        public static void ParaYuv420(Imagem src, byte[] dst)
        {
            int W = src.L, H = src.A; int tamY = W * H, tamC = tamY / 4;
            fixed (byte* ps0 = src.Px) fixed (byte* pd0 = dst)
            {
                byte* ps = ps0, pY = pd0, pU = pd0 + tamY, pV = pd0 + tamY + tamC;
                Parallel.For(0, H / 2, j =>
                {
                    byte* l0 = ps + (long)(2 * j) * W * 4, l1 = l0 + W * 4;
                    byte* y0 = pY + (long)(2 * j) * W, y1 = y0 + W;
                    byte* u = pU + (long)j * (W / 2), v = pV + (long)j * (W / 2);
                    for (int x = 0; x < W; x += 2)
                    {
                        int b0 = l0[x * 4], g0 = l0[x * 4 + 1], r0 = l0[x * 4 + 2];
                        int b1 = l0[x * 4 + 4], g1 = l0[x * 4 + 5], r1 = l0[x * 4 + 6];
                        int b2 = l1[x * 4], g2 = l1[x * 4 + 1], r2 = l1[x * 4 + 2];
                        int b3 = l1[x * 4 + 4], g3 = l1[x * 4 + 5], r3 = l1[x * 4 + 6];
                        y0[x] = (byte)(16 + ((47 * r0 + 157 * g0 + 16 * b0 + 128) >> 8));
                        y0[x + 1] = (byte)(16 + ((47 * r1 + 157 * g1 + 16 * b1 + 128) >> 8));
                        y1[x] = (byte)(16 + ((47 * r2 + 157 * g2 + 16 * b2 + 128) >> 8));
                        y1[x + 1] = (byte)(16 + ((47 * r3 + 157 * g3 + 16 * b3 + 128) >> 8));
                        int r = r0 + r1 + r2 + r3, g = g0 + g1 + g2 + g3, b = b0 + b1 + b2 + b3;   // soma de 4
                        u[x >> 1] = (byte)(128 + ((-26 * r - 87 * g + 113 * b + 512) >> 10));
                        v[x >> 1] = (byte)(128 + ((113 * r - 103 * g - 10 * b + 512) >> 10));
                    }
                });
            }
        }

        // Desenha "src" dentro de "dst" (já do tamanho do quadro de saída), bilinear.
        // caber = mostra a imagem inteira (faixas pretas se a proporção for outra); preencher = cobre tudo (corta as sobras).
        public static void Ajustar(Imagem src, Imagem dst, bool preencher)
        {
            int SW = src.L, SH = src.A, DW = dst.L, DH = dst.A;
            if (SW == DW && SH == DH) { Buffer.BlockCopy(src.Px, 0, dst.Px, 0, dst.Px.Length); return; }
            double s = preencher ? Math.Max((double)DW / SW, (double)DH / SH) : Math.Min((double)DW / SW, (double)DH / SH);
            double dw = SW * s, dh = SH * s, ox = (DW - dw) / 2, oy = (DH - dh) / 2;
            int x0 = Math.Max(0, (int)Math.Round(ox)), x1 = Math.Min(DW, (int)Math.Round(ox + dw));
            int y0 = Math.Max(0, (int)Math.Round(oy)), y1 = Math.Min(DH, (int)Math.Round(oy + dh));
            if (x0 > 0 || y0 > 0 || x1 < DW || y1 < DH) Preto(dst);

            var ix = new int[DW]; var ix1 = new int[DW]; var fx = new int[DW];
            for (int x = x0; x < x1; x++)
            {
                double sx = (x - ox + 0.5) / s - 0.5;
                int i = (int)Math.Floor(sx); int f = (int)((sx - i) * 256);
                if (i < 0) { i = 0; f = 0; }
                if (i >= SW - 1) { i = SW - 1; f = 0; }
                ix[x] = i; ix1[x] = Math.Min(i + 1, SW - 1); fx[x] = f;
            }
            fixed (byte* ps0 = src.Px) fixed (byte* pd0 = dst.Px)
            {
                uint* ps = (uint*)ps0, pd = (uint*)pd0;
                Parallel.For(y0, y1, y =>
                {
                    double sy = (y - oy + 0.5) / s - 0.5;
                    int j = (int)Math.Floor(sy); int fy = (int)((sy - j) * 256);
                    if (j < 0) { j = 0; fy = 0; }
                    if (j >= SH - 1) { j = SH - 1; fy = 0; }
                    uint* l0 = ps + (long)j * SW, l1 = ps + (long)Math.Min(j + 1, SH - 1) * SW, o = pd + (long)y * DW;
                    for (int x = x0; x < x1; x++)
                    {
                        int f = fx[x];
                        uint a = Mistura(l0[ix[x]], l0[ix1[x]], f), b = Mistura(l1[ix[x]], l1[ix1[x]], f);
                        o[x] = Mistura(a, b, fy);
                    }
                });
            }
        }

        // (0.1.2) Desenha "src" dentro do retângulo "r" de "dst" (camadas), bilinear, sem apagar o que está em volta.
        // Fonte com alfa: chega PRÉ-MULTIPLICADA (sem franja nas bordas ao reduzir). opac = 0..256.
        // Devolve o retângulo realmente pintado (para a moldura).
        public static System.Drawing.Rectangle AjustarEm(Imagem src, Imagem dst, System.Drawing.Rectangle r, bool preencher, int opac)
        {
            int SW = src.L, SH = src.A, DW = dst.L, DH = dst.A;
            if (SW < 1 || SH < 1 || r.Width < 1 || r.Height < 1 || opac <= 0) return System.Drawing.Rectangle.Empty;
            double s = preencher ? Math.Max((double)r.Width / SW, (double)r.Height / SH) : Math.Min((double)r.Width / SW, (double)r.Height / SH);
            double dw = SW * s, dh = SH * s, ox = r.X + (r.Width - dw) / 2, oy = r.Y + (r.Height - dh) / 2;
            int x0 = Math.Max(Math.Max(0, r.X), (int)Math.Round(ox)), x1 = Math.Min(Math.Min(DW, r.Right), (int)Math.Round(ox + dw));
            int y0 = Math.Max(Math.Max(0, r.Y), (int)Math.Round(oy)), y1 = Math.Min(Math.Min(DH, r.Bottom), (int)Math.Round(oy + dh));
            if (x1 <= x0 || y1 <= y0) return System.Drawing.Rectangle.Empty;
            bool alfa = src.TemAlfa; opac = Math.Min(256, opac);
            // atalho: mesmo tamanho, sem transparência, dentro do quadro (ex.: fundo na tela toda) → cópia direta das linhas
            if (!alfa && opac >= 256 && SW == r.Width && SH == r.Height && r.X >= 0 && r.Y >= 0 && r.Right <= DW && r.Bottom <= DH)
            {
                Parallel.For(0, SH, y => Buffer.BlockCopy(src.Px, y * SW * 4, dst.Px, ((r.Y + y) * DW + r.X) * 4, SW * 4));
                return r;
            }
            var ix = new int[x1 - x0]; var ix1 = new int[x1 - x0]; var fx = new int[x1 - x0];
            for (int x = x0; x < x1; x++)
            {
                double sx = (x - ox + 0.5) / s - 0.5;
                int i = (int)Math.Floor(sx); int f = (int)((sx - i) * 256);
                if (i < 0) { i = 0; f = 0; }
                if (i >= SW - 1) { i = SW - 1; f = 0; }
                ix[x - x0] = i; ix1[x - x0] = Math.Min(i + 1, SW - 1); fx[x - x0] = f;
            }
            fixed (byte* ps0 = src.Px) fixed (byte* pd0 = dst.Px)
            {
                uint* ps = (uint*)ps0, pd = (uint*)pd0;
                Parallel.For(y0, y1, y =>
                {
                    double sy = (y - oy + 0.5) / s - 0.5;
                    int j = (int)Math.Floor(sy); int fy = (int)((sy - j) * 256);
                    if (j < 0) { j = 0; fy = 0; }
                    if (j >= SH - 1) { j = SH - 1; fy = 0; }
                    uint* l0 = ps + (long)j * SW, l1 = ps + (long)Math.Min(j + 1, SH - 1) * SW, o = pd + (long)y * DW;
                    for (int x = x0; x < x1; x++)
                    {
                        int q = x - x0, f = fx[q];
                        uint c = Mistura(Mistura(l0[ix[q]], l0[ix1[q]], f), Mistura(l1[ix[q]], l1[ix1[q]], f), fy);
                        if (alfa)
                        {
                            if (opac < 256) c = Vezes(c, opac);
                            int a = (int)(c >> 24);
                            if (a == 0) continue;
                            o[x] = (c + Vezes(o[x], 256 - a - (a >> 7))) | 0xFF000000;      // pré-multiplicado: c + fundo·(1 − a)
                        }
                        else o[x] = (opac >= 256 ? c : Mistura(o[x], c, opac)) | 0xFF000000;
                    }
                });
            }
            return new System.Drawing.Rectangle(x0, y0, x1 - x0, y1 - y0);
        }

        // cor · k/256, os 4 canais
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static uint Vezes(uint c, int k)
        {
            uint uk = (uint)k;
            return ((((c & 0x00FF00FF) * uk) >> 8) & 0x00FF00FF) | ((((c >> 8) & 0x00FF00FF) * uk) & 0xFF00FF00);
        }

        // alfa direto → pré-multiplicado
        public static void PreMultiplicar(Imagem src, Imagem dst)
        {
            fixed (byte* s0 = src.Px) fixed (byte* d0 = dst.Px)
            {
                uint* s = (uint*)s0, d = (uint*)d0; int L = src.L;
                Parallel.For(0, src.A, y =>
                {
                    for (long i = (long)y * L, fim = i + L; i < fim; i++)
                    {
                        uint c = s[i]; int a = (int)(c >> 24);
                        d[i] = a == 255 ? c : a == 0 ? 0 : (Vezes(c, a + (a >> 7)) & 0x00FFFFFF) | (c & 0xFF000000);
                    }
                });
            }
        }

        // moldura clara em volta de uma camada (câmera no canto)
        public static void Moldura(Imagem d, System.Drawing.Rectangle r, int t)
        {
            const uint cor = 0xFFF2F2F2;
            int x0 = Math.Max(0, r.X - t), x1 = Math.Min(d.L, r.Right + t), y0 = Math.Max(0, r.Y - t), y1 = Math.Min(d.A, r.Bottom + t);
            fixed (byte* p0 = d.Px)
            {
                uint* p = (uint*)p0;
                for (int y = y0; y < y1; y++)
                {
                    bool faixa = y < r.Y || y >= r.Bottom;
                    uint* l = p + (long)y * d.L;
                    if (faixa) for (int x = x0; x < x1; x++) l[x] = cor;
                    else
                    {
                        for (int x = x0; x < Math.Min(r.X, x1); x++) l[x] = cor;
                        for (int x = Math.Max(r.Right, x0); x < x1; x++) l[x] = cor;
                    }
                }
            }
        }

        // (0.1.33) moldura de celular (genérica, sem marca) em volta da tela r: corpo escuro com cantos redondos, aro
        // claro fino, cantos da tela arredondados e a "ilha" no alto. Bordas suavizadas (1 px) para não serrilhar.
        // cópia de um pedaço do quadro (recortado ao quadro), para desfazer o que caiu fora dos cantos redondos
        public static uint[] Copiar(Imagem d, System.Drawing.Rectangle r)
        {
            var c = new uint[Math.Max(0, r.Width) * Math.Max(0, r.Height)];
            fixed (byte* p0 = d.Px)
            {
                uint* p = (uint*)p0;
                for (int y = 0; y < r.Height; y++)
                {
                    int yy = r.Y + y; if (yy < 0 || yy >= d.A) continue;
                    for (int x = 0; x < r.Width; x++) { int xx = r.X + x; if (xx >= 0 && xx < d.L) c[y * r.Width + x] = p[(long)yy * d.L + xx]; }
                }
            }
            return c;
        }

        public static void Celular(Imagem d, System.Drawing.Rectangle r, uint[] antes = null)
        {
            // medidas de um celular de 6,1" (tela 393 pt de largura): borda ≈ 3,4% do aparelho, cantos da tela ≈ 55 pt,
            // ilha 126 × 37 pt a 11 pt do alto
            float t = Math.Max(3, r.Width * 0.0365f);                  // espessura do corpo em volta da tela
            float ri = Math.Max(6, r.Width * 0.14f), ro = ri + t;      // raios dos cantos: tela e corpo
            float cx0 = r.X - t, cy0 = r.Y - t, cx1 = r.Right + t, cy1 = r.Bottom + t;
            float iw = r.Width * 0.32f, ih = Math.Max(4, r.Width * 0.094f), ix = r.X + (r.Width - iw) / 2, iy = r.Y + r.Width * 0.028f;
            int x0 = Math.Max(0, (int)cx0 - 2), x1 = Math.Min(d.L, (int)cx1 + 2), y0 = Math.Max(0, (int)cy0 - 2), y1 = Math.Min(d.A, (int)cy1 + 2);
            const uint corpo = 0xFF141416, aro = 0xFF9A9CA3, ilha = 0xFF050506;
            // distância (com sinal) até um retângulo de cantos redondos: < 0 dentro
            static float Dist(float px, float py, float ax, float ay, float bx, float by, float rad)
            {
                float qx = Math.Max(Math.Max(ax + rad - px, px - (bx - rad)), 0), qy = Math.Max(Math.Max(ay + rad - py, py - (by - rad)), 0);
                float fora = MathF.Sqrt(qx * qx + qy * qy);
                float dentro = Math.Min(Math.Max(Math.Max(ax + rad - px, px - (bx - rad)), Math.Max(ay + rad - py, py - (by - rad))), 0);
                return fora + dentro - rad;
            }
            static uint Mistura(uint baixo, uint cima, float k)
            {
                if (k <= 0) return baixo; if (k >= 1) return cima | 0xFF000000;
                int a = (int)(k * 256);
                int C(int s) { int b = (int)(baixo >> s) & 255, c = (int)(cima >> s) & 255; return b + (((c - b) * a) >> 8); }
                return 0xFF000000 | (uint)C(16) << 16 | (uint)C(8) << 8 | (uint)C(0);
            }
            fixed (byte* p0 = d.Px)
            {
                uint* p = (uint*)p0;
                for (int y = y0; y < y1; y++)
                {
                    uint* l = p + (long)y * d.L; float py = y + 0.5f;
                    for (int x = x0; x < x1; x++)
                    {
                        float px = x + 0.5f;
                        float dOut = Dist(px, py, cx0, cy0, cx1, cy1, ro);
                        bool naCaixa = antes != null && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
                        if (dOut > 1)                                                    // fora do aparelho
                        {
                            if (naCaixa) l[x] = antes[(y - r.Y) * r.Width + (x - r.X)];  // a imagem não vaza pelos cantos
                            continue;
                        }
                        if (naCaixa && dOut > 0) l[x] = Mistura(antes[(y - r.Y) * r.Width + (x - r.X)], l[x], 1 - dOut);
                        float dIn = Dist(px, py, r.X, r.Y, r.Right, r.Bottom, ri);
                        float dIl = Dist(px, py, ix, iy, ix + iw, iy + ih, ih / 2);
                        uint c = l[x];
                        if (dIn > -1)                                                    // corpo (e a borda da tela)
                        {
                            uint cor = dOut > -2.5f ? aro : corpo;                       // aro claro fino por fora
                            c = Mistura(c, cor, Math.Min(Math.Clamp(1 - dOut, 0, 1), Math.Clamp(dIn + 1, 0, 1) + (dIn > 0 ? 1 : 0)));
                        }
                        if (dIl < 1) c = Mistura(c, ilha, Math.Clamp(1 - dIl, 0, 1));
                        l[x] = c;
                    }
                }
            }
        }

        // a + (b − a)·k/256, dois canais de cada vez
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static uint Mistura(uint a, uint b, int k)
        {
            if (k == 0) return a;
            uint ik = (uint)(256 - k), uk = (uint)k;
            uint rb = (((a & 0x00FF00FF) * ik + (b & 0x00FF00FF) * uk) >> 8) & 0x00FF00FF;
            uint ag = ((((a >> 8) & 0x00FF00FF) * ik + ((b >> 8) & 0x00FF00FF) * uk)) & 0xFF00FF00;
            return rb | ag;
        }

        public static void Preto(Imagem d)
        {
            fixed (byte* p0 = d.Px) { uint* p = (uint*)p0; long n = (long)d.L * d.A; for (long i = 0; i < n; i++) p[i] = 0xFF000000; }
        }

        // Esmaecer: saída = de·(1−t) + para·t
        public static void Esmaecer(Imagem de, Imagem para, Imagem saida, double t)
        {
            int k = Math.Clamp((int)(t * 256), 0, 256), L = saida.L;
            fixed (byte* a0 = de.Px) fixed (byte* b0 = para.Px) fixed (byte* o0 = saida.Px)
            {
                uint* a = (uint*)a0, b = (uint*)b0, o = (uint*)o0;
                Parallel.For(0, saida.A, y =>
                {
                    long i0 = (long)y * L;
                    for (long i = i0; i < i0 + L; i++) o[i] = Mistura(a[i], b[i], k);
                });
            }
        }

        // Virar página: a cena que sai gira em torno da borda esquerda (vai estreitando e escurecendo)
        // e revela a nova embaixo, com uma sombra junto da dobra
        public static void VirarPagina(Imagem de, Imagem para, Imagem saida, double t)
        {
            int L = saida.L, A = saida.A;
            double suave = 0.5 - 0.5 * Math.Cos(Math.PI * t);                 // começa e termina devagar
            int largVelha = Math.Max(0, (int)(L * Math.Cos(suave * Math.PI / 2)));
            int escuro = (int)(suave * 150), sombra = Math.Max(1, L / 24);
            int fimSombra = Math.Min(L, largVelha + sombra);
            // por coluna, uma vez por quadro: de onde vem o pixel da página velha e quanto escurece a sombra
            var col = new int[Math.Max(1, largVelha)];
            for (int x = 0; x < largVelha; x++) col[x] = (int)((long)x * L / largVelha);
            var somb = new int[sombra];
            for (int d = 0; d < sombra; d++) somb[d] = (int)(110 * (1 - (double)d / sombra) * (1 - suave));
            fixed (byte* a0 = de.Px) fixed (byte* b0 = para.Px) fixed (byte* o0 = saida.Px)
            {
                uint* a = (uint*)a0, b = (uint*)b0, o = (uint*)o0;
                Parallel.For(0, A, y =>
                {
                    uint* la = a + (long)y * L, lb = b + (long)y * L, lo = o + (long)y * L;
                    for (int x = 0; x < largVelha; x++) lo[x] = Mistura(la[col[x]], 0xFF000000, escuro);
                    for (int x = largVelha; x < fimSombra; x++) lo[x] = Mistura(lb[x], 0xFF000000, somb[x - largVelha]);
                    if (fimSombra < L) Buffer.MemoryCopy(lb + fimSombra, lo + fimSombra, (L - fimSombra) * 4L, (L - fimSombra) * 4L);
                });
            }
        }

        // Reduz para o monitor da tela (RGBA, para o canvas do HTML), pegando o pixel do meio de cada bloco
        // (0.1.9) miniatura: média de 4 pontos por pixel (bem reduzida, o ponto único serrilha); sai em RGBA
        public static void Miniatura(Imagem src, byte* destino, int ML, int MA)
        {
            int L = src.L, A = src.A;
            fixed (byte* s0 = src.Px)
            {
                byte* d = destino;
                for (int y = 0; y < MA; y++)
                {
                    byte* l1 = s0 + (long)((y * 4 + 1) * A / (MA * 4)) * L * 4, l2 = s0 + (long)((y * 4 + 3) * A / (MA * 4)) * L * 4;
                    for (int x = 0; x < ML; x++, d += 4)
                    {
                        int x1 = (x * 4 + 1) * L / (ML * 4) * 4, x2 = (x * 4 + 3) * L / (ML * 4) * 4;
                        d[0] = (byte)((l1[x1 + 2] + l1[x2 + 2] + l2[x1 + 2] + l2[x2 + 2]) >> 2);
                        d[1] = (byte)((l1[x1 + 1] + l1[x2 + 1] + l2[x1 + 1] + l2[x2 + 1]) >> 2);
                        d[2] = (byte)((l1[x1] + l1[x2] + l2[x1] + l2[x2]) >> 2);
                        d[3] = 255;
                    }
                }
            }
        }
        public static void Monitor(Imagem src, byte* destino, int ML, int MA)
        {
            int L = src.L, A = src.A;
            fixed (byte* s0 = src.Px)
            {
                uint* s = (uint*)s0; uint* d = (uint*)destino;
                for (int y = 0; y < MA; y++)
                {
                    uint* ls = s + (long)((y * A + A / 2) / MA) * L, ld = d + (long)y * ML;
                    for (int x = 0; x < ML; x++)
                    {
                        uint c = ls[(x * L + L / 2) / ML];
                        ld[x] = (c & 0xFF00FF00) | ((c >> 16) & 0xFF) | ((c & 0xFF) << 16);   // BGRA → RGBA
                    }
                }
            }
        }
    }
}
