// (0.1.33) 🎓 Treinamento online pelo Google Meet
// Uma cena para cada programa aberto (captura da janela), "só eu" (a câmera) e "só o celular"; em todas elas
// 👤 eu no canto e 📱 o celular com a moldura, ligados e desligados de uma vez. As cenas têm id "trn-…" e ficam
// no grupo 🎓 Treinamento do Ao vivo, longe das cenas da igreja.
'use strict';

// programas da série, na ordem da aula: processo → nome da cena → um pedaço do título (para achar a janela)
const TRN_PROGRAMAS = [
  ['MiguelAngelus', 'MiguelAngelus', 'Projeção para a Missa'],
  ['MiguelAngelusCast', 'Cast', 'MiguelAngelus Cast'],
  ['SecretariaMiguelAngelus', 'Secretaria', 'Secretaria MiguelAngelus'],
  ['MiguelAngelusMesa', 'Mesa', 'MiguelAngelus Mesa'],
  ['ClaraStudio', 'Clara Studio', 'Clara Studio'],
  ['ClaraPress', 'Clara Press', 'Clara Press'],
  ['MiguelAngelus Ticket', 'Ticket', 'MiguelAngelus Ticket'],
  ['MiguelAngelusPTZ', 'PTZ USB', 'PTZ'],
];
const TRN = { janelas: [], marcadas: null };
const trnLs = (k, v) => { try { if (v === undefined) return localStorage.getItem(k); localStorage.setItem(k, v); } catch (_) {} return null; };

// o título sem o número da versão ("MiguelAngelus 1.9.32 — Projeção para a Missa" → "— Projeção para a Missa"):
// a cena continua achando a janela depois de uma atualização
function trnTitulo(t) {
  const partes = (t || '').split(/\s*\d+(?:\.\d+)+\s*/).map(s => s.trim()).filter(Boolean);
  return partes.sort((a, b) => b.length - a.length)[0] || t || '';
}
const trnChave = s => s.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 40);

function trnPedir() { enviar({ tipo: 'capturas' }); enviar({ tipo: 'fontesNdi' }); }
$('nav [data-tela="treino"]').addEventListener('click', () => { trnPedir(); trnEstado(); });
$('#trnAtualizar').onclick = trnPedir;

window.chrome?.webview?.addEventListener('message', ev => {
  const m = ev.data; if (!m) return;
  if (m.tipo === 'capturas') trnCapturas(m);
  else if (m.tipo === 'fontesNdi') trnNdi(m.lista || []);
  else if (m.tipo === 'treinoMsg') $('#trnMsg').textContent = m.texto || '';
});

function trnOpcoes(sel, grupos, guardado) {
  const atual = sel.value || guardado;
  sel.innerHTML = grupos.filter(g => g.itens.length).map(g => `<optgroup label="${esc(g.rot)}">${g.itens.map(x => `<option value="${esc(x.spec)}">${esc(x.nome)}</option>`).join('')}</optgroup>`).join('');
  if (atual && [...sel.options].some(o => o.value === atual)) sel.value = atual;
}
let trnNdiLista = [], trnWebcams = [];
function trnNdi(lista) { trnNdiLista = lista; trnCameras(); }
function trnCameras() {
  const ndi = trnNdiLista.map(n => ({ spec: 'ndi:' + n, nome: '📡 ' + n }));
  trnOpcoes($('#trnCamEu'), [
    { rot: 'Câmera USB (Pixy, webcam)', itens: trnWebcams.map(x => ({ spec: x.spec, nome: '🎥 ' + x.nome })) },
    { rot: 'NDI', itens: ndi },
  ], trnLs('trnEu'));
  trnOpcoes($('#trnCamCel'), [
    { rot: 'Página do celular no PC', itens: [{ spec: 'janela:msedge|MiguelAngelus', nome: 'MiguelAngelus no PC, do tamanho de um iPhone (abrir abaixo)' }] },
    { rot: 'NDI (ex.: NDI HX Capture no iPhone)', itens: ndi },
  ], trnLs('trnCel'));
}
$('#trnCamEu').onchange = () => trnLs('trnEu', $('#trnCamEu').value);
$('#trnCamCel').onchange = () => trnLs('trnCel', $('#trnCamCel').value);

function trnCapturas(m) {
  trnWebcams = m.webcams || []; trnCameras();
  const js = (m.janelas || []).map(x => {
    const proc = x.spec.slice(7).split('|')[0], tit = x.spec.slice(7).split('|').slice(1).join('|');
    return { proc, tit, nome: x.nome };
  });
  // o próprio Cast não vem na lista de janelas; e os programas da série fechados agora também entram
  // (a cena acha a janela quando o programa abrir)
  js.push({ proc: 'MiguelAngelusCast', tit: 'MiguelAngelus Cast', nome: 'MiguelAngelus Cast (MiguelAngelusCast)' });
  for (const [proc, nome, tit] of TRN_PROGRAMAS)
    if (!js.some(j => j.proc.toLowerCase() === proc.toLowerCase())) js.push({ proc, tit, nome: nome + ' (fechado agora: abra antes da aula)' });
  const ordem = p => { const i = TRN_PROGRAMAS.findIndex(x => x[0].toLowerCase() === p.toLowerCase()); return i < 0 ? 99 : i; };
  const vistos = new Set();
  TRN.janelas = js.sort((a, b) => ordem(a.proc) - ordem(b.proc) || a.nome.localeCompare(b.nome)).map(j => {
    const prog = TRN_PROGRAMAS.find(x => x[0].toLowerCase() === j.proc.toLowerCase());
    // da série: marcada a 1ª janela de cada programa (no MiguelAngelus, a janela principal, não o telão)
    const principal = prog && !vistos.has(j.proc) && !/Tel[aã]o|Letras/i.test(j.tit);
    if (principal) vistos.add(j.proc);
    const nome = prog && principal ? prog[1] : trnTitulo(j.tit).replace(/^[—–-]\s*/, '');
    return { spec: 'janela:' + j.proc + '|' + trnTitulo(j.tit), nome, rotulo: j.nome, marcada: !!principal };
  });
  trnRenderJanelas();
}
function trnRenderJanelas() {
  const salvas = (() => { try { return JSON.parse(trnLs('trnMarcadas') || 'null'); } catch (_) { return null; } })();
  $('#trnJanelas').innerHTML = `
    <label class="trn-j"><input type="checkbox" data-fixa="eu" checked> 👤 Só eu (a câmera inteira, para mostrar a PTZ)</label>
    ${TRN.janelas.map((j, i) => `<label class="trn-j" title="${esc(j.rotulo)}"><input type="checkbox" data-i="${i}" ${(salvas ? salvas.includes(j.spec) : j.marcada) ? 'checked' : ''}>
      <input class="trn-nome" data-n="${i}" value="${esc(j.nome)}"> <span class="dica">${esc(j.rotulo)}</span></label>`).join('')}
    <label class="trn-j"><input type="checkbox" data-fixa="celular" checked> 📱 Só o celular (grande, no meio)</label>`;
}

$('#trnAbrirCel').onclick = () => enviar({ tipo: 'treinoCelular' });
$('#trnMontar').onclick = () => {
  const eu = $('#trnCamEu').value, cel = $('#trnCamCel').value;
  const cenas = [];
  const fixa = t => $(`#trnJanelas [data-fixa="${t}"]`)?.checked;
  if (fixa('eu')) cenas.push({ chave: 'so-eu', nome: 'Só eu', tipo: 'eu' });
  const marcadas = [];
  $$('#trnJanelas [data-i]').forEach(c => {
    if (!c.checked) return;
    const j = TRN.janelas[+c.dataset.i]; marcadas.push(j.spec);
    const nome = $(`#trnJanelas [data-n="${c.dataset.i}"]`).value.trim() || j.nome;
    cenas.push({ chave: trnChave(nome) || 'janela-' + c.dataset.i, nome, fonte: j.spec, tipo: 'janela' });
  });
  if (fixa('celular')) cenas.push({ chave: 'so-celular', nome: 'Só o celular', tipo: 'celular' });
  trnLs('trnMarcadas', JSON.stringify(marcadas));
  if (!cenas.length) return $('#trnMsg').textContent = 'Marque ao menos uma cena.';
  enviar({ tipo: 'treinoMontar', cenas, eu, cel });
  $('#trnMsg').textContent = `${cenas.length} cenas montadas no grupo 🎓 Treinamento.`;
};

// ---------- painel do ar ----------
const trnCenasAtuais = () => (E.cenas || []).filter(c => (c.id || '').startsWith('trn-'));
const TRN_IDS = { eu: 'trn-eu', cel: 'trn-cel', logo: 'trn-logo', selo: 'trn-selo' };
const trnFundoLigado = () => trnCenasAtuais().some(c => (c.fonte || '').startsWith('recorte:') || (c.camadas || []).some(k => k.id === 'trn-eu' && (k.fonte || '').startsWith('recorte:')));
const trnLigada = qual => trnCenasAtuais().some(c => (qual !== 'cel' || (c.fonte || '').startsWith('janela:')) && (c.camadas || []).some(k => k.id === TRN_IDS[qual] && k.ligada));
const trnTem = qual => trnCenasAtuais().some(c => (c.camadas || []).some(k => k.id === TRN_IDS[qual]));
function trnEstado() {
  if ($('section[data-tela="treino"]').hidden) return;
  const cs = trnCenasAtuais();
  const aviso = c => c.estado && !/^(ok|abrindo|em espera)$/.test(c.estado) ? c.estado : '';
  $('#trnCenas').innerHTML = cs.length ? cs.map(c => `<button class="trn-cena ${c.id === E.programa ? 'pg' : ''}" data-id="${esc(c.id)}" title="${esc(aviso(c) || 'Pôr no ar')}">
      <b>${esc((c.nome || '').replace(/^🎓\s*/, ''))}</b>${aviso(c) ? `<span class="dica">${esc(aviso(c))}</span>` : ''}</button>`).join('')
    : '<div class="dica">Monte as cenas ao lado (passo 4).</div>';
  const pg = (E.cenas || []).find(c => c.id === E.programa);
  $('#trnNoAr').textContent = pg ? 'no ar: ' + pg.nome : '';
  $('#trnEu').classList.toggle('on', trnLigada('eu'));
  $('#trnCel').classList.toggle('on', trnLigada('cel'));
  $('#trnFundo').classList.toggle('on', trnFundoLigado()); $('#trnFundo').disabled = !trnTem('eu') && !cs.some(c => c.id === 'trn-so-eu');
  for (const q of ['logo', 'selo']) { const b = $('#trn' + q[0].toUpperCase() + q.slice(1)); b.classList.toggle('on', trnLigada(q)); b.disabled = !trnTem(q); }
}
$('#trnCenas').addEventListener('click', e => { const b = e.target.closest('.trn-cena'); if (b) enviar({ tipo: 'direto', id: b.dataset.id }); });
$('#trnEu').onclick = () => enviar({ tipo: 'treinoLigar', qual: 'eu', ligada: !trnLigada('eu') });
$('#trnCel').onclick = () => enviar({ tipo: 'treinoLigar', qual: 'cel', ligada: !trnLigada('cel') });
$('#trnLogo').onclick = () => enviar({ tipo: 'treinoLigar', qual: 'logo', ligada: !trnLigada('logo') });
$('#trnSelo').onclick = () => enviar({ tipo: 'treinoLigar', qual: 'selo', ligada: !trnLigada('selo') });
$('#trnSaida').onclick = () => enviar({ tipo: 'janelaSaida' });

// ---------- 🌄 fundo atrás de mim ----------
// a escolha fica guardada; "Uma imagem…" pede o arquivo (a resposta "imagemEscolhida" é a mesma do + Cena)
let trnEsperaImagem = false;
function trnFundoSpec() {
  const v = $('#trnFundoEsc').value;
  if (v !== 'imagem') return v;
  const img = trnLs('trnFundoImagem'); return img ? 'imagem:' + img : 'desfoque';
}
function trnMostrarFundo() {
  const img = trnLs('trnFundoImagem');
  $('#trnFundoImg').textContent = $('#trnFundoEsc').value === 'imagem' ? (img ? '🖼 ' + img.split(/[\\/]/).pop() : 'Escolha a imagem…') : '';
}
(() => { const g = trnLs('trnFundoEsc'); if (g && [...$('#trnFundoEsc').options].some(o => o.value === g)) $('#trnFundoEsc').value = g; trnMostrarFundo(); })();
$('#trnFundoEsc').onchange = () => {
  trnLs('trnFundoEsc', $('#trnFundoEsc').value);
  if ($('#trnFundoEsc').value === 'imagem') { trnEsperaImagem = true; enviar({ tipo: 'escolherImagem' }); }
  trnMostrarFundo();
  if (trnFundoLigado()) enviar({ tipo: 'treinoLigar', qual: 'fundo', ligada: true, fundo: trnFundoSpec() });   // já ligado: troca na hora
};
window.chrome?.webview?.addEventListener('message', ev => {
  const m = ev.data; if (m?.tipo !== 'imagemEscolhida' || !trnEsperaImagem) return;
  trnEsperaImagem = false;
  if (m.caminho) { trnLs('trnFundoImagem', m.caminho); trnMostrarFundo(); if (trnFundoLigado()) enviar({ tipo: 'treinoLigar', qual: 'fundo', ligada: true, fundo: trnFundoSpec() }); }
});
// (0.1.33) 🎯 a câmera do 👤 segue o maior rosto (Pixy pela USB, câmeras de rede por VISCA)
let trnSeguindo = false;
$('#trnSeguir').onclick = () => { trnSeguindo = !trnSeguindo; $('#trnSeguir').classList.toggle('on', trnSeguindo); enviar({ tipo: 'treinoSeguir', ligar: trnSeguindo, cam: $('#trnCamEu').value, pessoa: $('#trnPessoa').value }); };
// 🎯 quem seguir: os rostos cadastrados (com consentimento) da aba Câmera que segue; trocar com o Seguir ligado já passa a seguir a outra pessoa
function trnPessoas(lista) {
  const s = $('#trnPessoa'), atual = s.value;
  s.innerHTML = '<option value="">o maior rosto</option>' + (lista || []).map(p => `<option value="${esc(p.id)}">${esc(p.nome)}</option>`).join('');
  if ([...s.options].some(o => o.value === atual)) s.value = atual;
}
$('#trnPessoa').onchange = () => { if (trnSeguindo) enviar({ tipo: 'treinoSeguir', ligar: true, cam: $('#trnCamEu').value, pessoa: $('#trnPessoa').value }); };
window.chrome?.webview?.addEventListener('message', ev => { if (ev.data?.tipo === 'rtPessoas') trnPessoas(ev.data.lista); });
window.chrome?.webview?.addEventListener('message', ev => { const m = ev.data; if (m?.tipo !== 'treinoSeguir') return; trnSeguindo = !!m.ligado; $('#trnSeguir').classList.toggle('on', trnSeguindo); if (m.texto) $('#trnMsg').textContent = m.texto; });
$('#trnFundo').onclick = () => enviar({ tipo: 'treinoLigar', qual: 'fundo', ligada: !trnFundoLigado(), fundo: trnFundoSpec() });