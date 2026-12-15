'use strict';
/*
 * (0.1.33) MAT-0054: Via Sacra no Ao vivo e o Banco de imagens.
 * Via Sacra: o painel aparece quando a capa é um Evento com o desenho da Quaresma (ou quando já há uma estação na tela).
 * A tarja e a pintura são camadas das cenas ("estacao:tarja" e "estacao:imagem"); quem desenha é o programa (ViaSacra.cs).
 * Banco: coleções de imagens (Natal, Via Sacra…) que a nuvem da paróquia leva para os outros computadores.
 */
const VS = { m: null };
function vsMostrar() {
  const m = VS.m; if (!m) return;
  const c = (typeof CP !== 'undefined' && CP.cfg) || {};
  const quaresma = c.Tipo === 'evento' && c.Tema === 'quaresma';
  $('#vsPn').hidden = !(quaresma || m.atual > 0);
}
function renderViaSacra(m) {
  VS.m = m;
  const e = m.estacoes.find(x => x.n === m.atual);
  $('#vsConta').textContent = m.atual > 0 && m.atual <= 14 ? `${m.atual} de 14` : m.atual === 15 ? 'Ressurreição' : 'tarja escondida';
  $('#vsAtual').innerHTML = e ? `<b>${esc(e.rotulo)}</b><br>${esc(e.titulo)}` : '<span class="dica">Nenhuma estação na tela. Aperte <b>Próxima estação</b> para mostrar a 1ª.</span>';
  $('#vsProx').textContent = m.atual >= m.total ? 'Última estação' : m.atual === 0 ? 'Mostrar a 1ª estação ▶' : 'Próxima estação ▶';
  $('#vsProx').disabled = m.atual >= m.total;
  $('#vsAnt').disabled = m.atual <= 0;
  $('#vsEsc').disabled = m.atual <= 0;
  $('#vsLista').innerHTML = m.estacoes.map(x => `<button class="peq ${x.n === m.atual ? 'ligado' : ''}" data-vs="${x.n}" title="${esc(x.rotulo + ' · ' + x.titulo)}${x.imagem ? '' : ' (sem pintura no Banco de imagens)'}">${esc(x.romano)}${x.imagem ? '' : '<s>·</s>'}</button>`).join('');
  $('#vsRess').checked = !!m.ressurreicao;
  vsMostrar();
}
$('#vsProx').onclick = () => enviar({ tipo: 'viaSacra', acao: 'proxima' });
$('#vsAnt').onclick = () => enviar({ tipo: 'viaSacra', acao: 'anterior' });
$('#vsEsc').onclick = () => enviar({ tipo: 'viaSacra', acao: 'esconder' });
$('#vsLista').addEventListener('click', e => { const b = e.target.closest('[data-vs]'); if (b) enviar({ tipo: 'viaSacra', acao: 'ir', n: +b.dataset.vs }); });
$('#vsRess').onchange = e => enviar({ tipo: 'viaSacra', acao: 'ressurreicao', sim: e.target.checked });

// ---------- banco de imagens ----------
const BC = { m: null, onde: 'capa' };
function abrirBanco(onde) {
  BC.onde = onde || 'capa';
  $('#bcDica').innerHTML = BC.onde === 'camada'
    ? 'Clique numa imagem para pôr <b>por cima da cena</b> (como uma camada).'
    : 'Clique numa imagem para usar <b>na capa</b>: ela entra no arco (ou no quadro da imagem do modelo).';
  enviar({ tipo: 'bancoPedir' });
  const d = $('#dlgBanco'); if (!d.open) d.showModal();
}
function renderBanco(m) {
  BC.m = m;
  $('#bcEstado').textContent = m.estado || (m.conectado ? '' : 'A nuvem não está conectada: o banco fica só neste computador.');
  $('#bcSinc').disabled = !!m.rodando;
  if (m.msg) { $('#bcMsg').textContent = m.msg; clearTimeout(BC.t); BC.t = setTimeout(() => $('#bcMsg').textContent = '', 10000); }
  $('#bcColLista').innerHTML = m.colecoes.map(c => `<option value="${esc(c.nome)}">`).join('');
  $('#bcColecoes').innerHTML = m.colecoes.length ? m.colecoes.map(c => `
    <div class="bc-col"><div class="rot"><span>${esc(c.nome)} <span class="dica">· ${c.imagens.length}</span></span></div>
      <div class="bc-grade">${c.imagens.map(i => `<figure class="bc-img" data-usar="${esc(i.caminho)}" title="${esc(i.nome)}">
        <img src="${i.mini}" alt=""><figcaption>${esc(i.nome)}</figcaption>
        <button class="peq x" data-apagar="${esc(i.caminho)}" title="Mandar para a Lixeira (sai também da nuvem)">✕</button></figure>`).join('')}</div></div>`).join('')
    : '<p class="dica">O banco está vazio. Escreva o nome de uma coleção embaixo e adicione imagens.</p>';
}
$('#cpBanco').onclick = () => abrirBanco('capa');
$('#bcFechar').onclick = () => $('#dlgBanco').close();
$('#dlgBanco').addEventListener('click', e => { if (e.target === e.currentTarget) e.currentTarget.close(); });
$('#bcSinc').onclick = () => enviar({ tipo: 'bancoSinc' });
$('#bcImportar').onclick = () => enviar({ tipo: 'bancoImportar', colecao: $('#bcColNome').value });
$('#bcColecoes').addEventListener('click', e => {
  const x = e.target.closest('[data-apagar]');
  if (x) { e.stopPropagation(); if (confirm('Mandar esta imagem para a Lixeira? Ela sai também da nuvem da paróquia.')) enviar({ tipo: 'bancoApagar', caminho: x.dataset.apagar }); return; }
  const f = e.target.closest('[data-usar]'); if (!f) return;
  enviar({ tipo: 'bancoUsar', caminho: f.dataset.usar, onde: BC.onde, modo: (typeof CP !== 'undefined' && CP.modo) || 'capa' });
  $('#dlgBanco').close();
});
