'use strict';

const vscode = require('vscode');  // API VS Code (fournie par l'éditeur)
const fs = require('fs');      // lecture du fichier JSON de données
const path = require('path');    // manipulation des chemins

// Il est déclaré une fois ici et perma rechargé par la suite, c'est pour ça qu'il est en tête
let panel = null;

// Fonction nécessaire pour l'api, elle branche toutes les commande
function activate(context) {
  const command = vscode.commands.registerCommand('scribanPreview.open', fullCommande);

  context.subscriptions.push(command);

  // Va savoir pourquoi la syntaxe précédente ne marchait pas ici : pourtant on fait la même chose
  vscode.workspace.onDidSaveTextDocument(fullCommande, null, context.subscriptions);
}

function deactivate() { }

/**
 * C'est cette fonction qui contient toute la logique
 * @returns void
 */
async function fullCommande() {

  // Récupérer l'éditeur actif
  const editor = vscode.window.activeTextEditor;

  if (!editor) {
    vscode.window.showErrorMessage('Aucun fichier ouvert.');
    return;
  }

  // Récupérer le contenu du fichier courant
  const document = editor.document;
  let html = editor.document.getText();
  const folderUri = vscode.Uri.joinPath(document.uri, '..');

  // vscode.window.showInformationMessage('Hello World!');

  // Creation Webview
  if (panel == null) {
    panel = vscode.window.createWebviewPanel('htmlPreview', 'Aperçu',
      vscode.ViewColumn.Beside,
      {
        enableScripts: true,
        localResourceRoots: [folderUri]

      }
    );
  }

  const cssFileUri = vscode.Uri.joinPath(folderUri, chercheParam(html, ".css"));
  const cssContent = await vscode.workspace.fs.readFile(cssFileUri);
  const css = new TextDecoder('utf-8').decode(cssContent);

  const dataUri = vscode.Uri.joinPath(folderUri, chercheParam(html, ".json"));

  let data = {};
  try {
    const bytes = await vscode.workspace.fs.readFile(dataUri);
    data = JSON.parse(new TextDecoder('utf-8').decode(bytes));
  } catch (e) {
    vscode.window.showWarningMessage(`data non chargées : ${e.message}`);
  }

  let documentHtml = html.replace("</head>", `<style>${css}</style></head>`);
  documentHtml = interpolerScriban(documentHtml, data)

  // Échapper le HTML pour l'attribut srcdoc
  const escapedHtml = documentHtml
    .replace(/&/g, '&amp;')
    .replace(/"/g, '&quot;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;');

  // La Webview contient uniquement l'iframe
  panel.webview.html = `
    <!DOCTYPE html>
    <html>
    <head>
        <style>
            html, body {
                margin: 0;
                padding: 0;
                width: 100%;
                height: 100%;
            }
 
            iframe {
                display: block;
                width: 100%;
                height: 100vh;
                border: none;
                background: white;
            }
        </style>
    </head>
    <body>
        <iframe srcdoc="${escapedHtml}"></iframe>
    </body>
    </html>
`;
}

function interpolerScriban(template, data = {}) {
  const ast = parserTemplate(decouperTemplate(template));
  return rendre(ast, [data]);
}

/* ---------- 1. Découpage texte / balises ---------- */
function decouperTemplate(tpl) {
  const re = /\{\{([-~]?)([\s\S]*?)([-~]?)\}\}/g;
  const tokens = [];
  let last = 0, m;

  while ((m = re.exec(tpl))) {
    if (m.index > last) tokens.push({ type: 'text', value: tpl.slice(last, m.index) });
    tokens.push({ type: 'tag', code: m[2].trim(), raw: m[0], trimG: !!m[1], trimD: !!m[3] });
    last = re.lastIndex;
  }
  if (last < tpl.length) tokens.push({ type: 'text', value: tpl.slice(last) });

  // Contrôle des espaces {{- ... -}}
  tokens.forEach((t, i) => {
    if (t.type !== 'tag') return;
    const prev = tokens[i - 1], next = tokens[i + 1];
    if (t.trimG && prev && prev.type === 'text') prev.value = prev.value.replace(/\s+$/, '');
    if (t.trimD && next && next.type === 'text') next.value = next.value.replace(/^\s+/, '');
  });
  return tokens;
}

/* ---------- 2. Construction de l'arbre ---------- */
function parserTemplate(tokens) {
  const root = [];
  const pile = [{ node: null, cible: root }];

  for (const tok of tokens) {
    const top = pile[pile.length - 1];
    if (tok.type === 'text') { top.cible.push(tok); continue; }

    const code = tok.code;
    let m;

    if ((m = code.match(/^if\s+([\s\S]+)$/))) {
      const node = { type: 'if', branches: [{ cond: m[1], corps: [] }], sinon: null };
      top.cible.push(node);
      pile.push({ node, cible: node.branches[0].corps });
    } else if ((m = code.match(/^(?:else\s*if|elsif)\s+([\s\S]+)$/))) {
      if (!top.node || top.node.type !== 'if') throw new Error(`"${code}" sans "if"`);
      const b = { cond: m[1], corps: [] };
      top.node.branches.push(b);
      top.cible = b.corps;
    } else if (code === 'else') {
      if (!top.node || top.node.type !== 'if') throw new Error('"else" sans "if"');
      top.node.sinon = [];
      top.cible = top.node.sinon;
    } else if ((m = code.match(/^for\s+([A-Za-z_]\w*)\s+in\s+([\s\S]+)$/))) {
      const node = { type: 'for', variable: m[1], expr: m[2], corps: [] };
      top.cible.push(node);
      pile.push({ node, cible: node.corps });
    } else if (code === 'end') {
      if (pile.length === 1) throw new Error('"end" en trop');
      pile.pop();
    } else {
      top.cible.push({ type: 'var', expr: code, raw: tok.raw }); // {{ variable }}
    }
  }
  if (pile.length > 1) throw new Error(`"end" manquant pour "${pile[pile.length - 1].node.type}"`);
  return root;
}

function echapperHtml(s) {
  return String(s)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

/* ---------- 3. Rendu ---------- */
function rendre(nodes, scopes) {
  let out = '';
  for (const n of nodes) {
    if (n.type === 'text') {
      out += n.value;
    } else if (n.type === 'var') {
      let v;
      try { v = evaluer(n.expr, scopes); } catch { out += n.raw; continue; }
      // Donnée absente : on garde la balise d'origine
      out += v === undefined ? n.raw : v === null ? '' : echapperHtml(v);
    } else if (n.type === 'if') {
      const b = n.branches.find(b => estVrai(evaluer(b.cond, scopes)));
      if (b) out += rendre(b.corps, scopes);
      else if (n.sinon) out += rendre(n.sinon, scopes);
    } else if (n.type === 'for') {
      const v = evaluer(n.expr, scopes);
      const liste = Array.isArray(v) ? v : v == null ? [] : [v];
      liste.forEach((item, i) => {
        const scope = {
          [n.variable]: item,
          for: {
            index: i, first: i === 0, last: i === liste.length - 1,
            length: liste.length, even: i % 2 === 0, odd: i % 2 === 1
          }
        };
        out += rendre(n.corps, [...scopes, scope]);
      });
    }
  }
  return out;
}

function estVrai(v) {
  return !(v === null || v === undefined || v === false || v === 0 || v === '' ||
    (Array.isArray(v) && v.length === 0));
}

function chercher(nom, scopes) {
  for (let i = scopes.length - 1; i >= 0; i--) {
    const s = scopes[i];
    if (s != null && Object.prototype.hasOwnProperty.call(s, nom)) return s[nom];
  }
  return undefined;
}

/**
 * 
 * @param {string} sHtml 
 * @param {string} param 
 */
function chercheParam(sHtml, param) {
  let aHtmlLines = sHtml.split("\n");
  let paramLine = "";
  for (let line of aHtmlLines) {
    if (line.includes(param)) {
      // vscode.window.showInformationMessage(line);
      paramLine = line;
    }
  }
  let aParamLine = paramLine.split("\"");
  for (let token of aParamLine) {
    if (token.includes(param)) {
      return token;
    }
  }

}

/* ---------- 4. Mini-évaluateur d'expressions (sans eval) ---------- */
function evaluer(expr, scopes) {
  const re = /\s*(?:(\d+(?:\.\d+)?)|("(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*')|(==|!=|<=|>=|&&|\|\||[<>!().\[\]])|([A-Za-z_$][\w$]*))\s*/y;
  const toks = [];
  while (re.lastIndex < expr.length) {
    const start = re.lastIndex;
    const m = re.exec(expr);
    if (!m) throw new Error(`Expression invalide : "${expr}" (position ${start})`);
    if (m[1]) toks.push({ t: 'num', v: parseFloat(m[1]) });
    else if (m[2]) toks.push({ t: 'str', v: m[2].slice(1, -1).replace(/\\(.)/g, '$1') });
    else if (m[3]) toks.push({ t: 'op', v: m[3] });
    else if (m[4]) toks.push({ t: 'id', v: m[4] });
  }

  let i = 0;
  const est = (t, v) => toks[i] && toks[i].t === t && toks[i].v === v;

  function ou() {
    let g = et();
    while (est('op', '||') || est('id', 'or')) { i++; const d = et(); g = estVrai(g) || estVrai(d); }
    return g;
  }
  function et() {
    let g = non();
    while (est('op', '&&') || est('id', 'and')) { i++; const d = non(); g = estVrai(g) && estVrai(d); }
    return g;
  }
  function non() {
    if (est('op', '!') || est('id', 'not')) { i++; return !estVrai(non()); }
    return comparaison();
  }
  function comparaison() {
    const g = primaire();
    const t = toks[i];
    if (t && t.t === 'op' && ['==', '!=', '<', '>', '<=', '>='].includes(t.v)) {
      i++;
      const d = primaire();
      switch (t.v) {
        case '==': return g == d;
        case '!=': return g != d;
        case '<': return g < d;
        case '>': return g > d;
        case '<=': return g <= d;
        case '>=': return g >= d;
      }
    }
    return g;
  }
  function primaire() {
    const t = toks[i++];
    if (!t) throw new Error(`Expression incomplète : "${expr}"`);
    let v;
    if (t.t === 'num' || t.t === 'str') return t.v;
    if (t.t === 'op' && t.v === '(') {
      v = ou();
      if (!est('op', ')')) throw new Error(`")" manquante : "${expr}"`);
      i++;
    } else if (t.t === 'id') {
      if (t.v === 'true') return true;
      if (t.v === 'false') return false;
      if (t.v === 'null' || t.v === 'nil') return null;
      v = chercher(t.v, scopes);
    } else {
      throw new Error(`Symbole inattendu "${t.v}" dans "${expr}"`);
    }
    // Accès membres : a.b / a[0] / a["b"]
    for (; ;) {
      if (est('op', '.')) {
        i++;
        const p = toks[i++];
        if (!p || p.t !== 'id') throw new Error(`Propriété attendue après "." : "${expr}"`);
        v = membre(v, p.v);
      } else if (est('op', '[')) {
        i++;
        const cle = ou();
        if (!est('op', ']')) throw new Error(`"]" manquant : "${expr}"`);
        i++;
        v = membre(v, cle);
      } else break;
    }
    return v;
  }
  function membre(obj, cle) {
    if (obj == null) return undefined;
    if (cle === 'size' && (Array.isArray(obj) || typeof obj === 'string')) return obj.length;
    return obj[cle];
  }

  const res = ou();
  if (i < toks.length) throw new Error(`Symbole en trop "${toks[i].v}" dans "${expr}"`);
  return res;
}
module.exports = { activate, deactivate };