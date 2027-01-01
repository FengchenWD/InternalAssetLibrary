const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'src/InternalAssetLibrary.Server/wwwroot/app.js'), 'utf8');
const functions = source.slice(source.indexOf('function updateAdminPagination'), source.indexOf('async function loadAdminTags'));

function workspace(api) {
  const nodes = new Map();
  const state = {
    adminAssetState: 'active', adminLutState: 'active',
    adminAssetPage: 1, adminLutPage: 1, adminAssetRequest: 0, adminLutRequest: 0
  };
  const get = key => {
    if (!nodes.has(key)) nodes.set(key, {
      textContent: '', innerHTML: '', disabled: false,
      classList: { toggle() {} }
    });
    return nodes.get(key);
  };
  const context = vm.createContext({
    state, api, $: get, categoryLabels: {},
    escapeHtml: String, formatBytes: String, formatDate: String
  });
  vm.runInContext(functions, context);
  return { state, nodes, get, context };
}

function pageResult(url, total) {
  const query = new URL(url, 'http://test').searchParams;
  const page = Number(query.get('page'));
  const pageSize = Number(query.get('pageSize'));
  const items = Array.from({ length: Math.max(0, Math.min(pageSize, total - (page - 1) * pageSize)) }, (_, offset) => ({
    id: (page - 1) * pageSize + offset + 1, name: 'item-' + ((page - 1) * pageSize + offset + 1)
  }));
  return { items, page, pageSize, total };
}

test('asset pagination reaches records after 100 and enables correct controls', async () => {
  const ui = workspace(async url => pageResult(url, 251));
  ui.state.adminAssetPage = 2;
  await ui.context.loadAdminAssets();
  assert.match(ui.get('#adminAssetRows').innerHTML, /item-101</);
  assert.match(ui.get('#adminAssetRows').innerHTML, /item-200</);
  assert.match(ui.get('#adminAssetPageInfo').textContent, /2 \/ 3/);
  assert.equal(ui.get('#adminAssetPrevious').disabled, false);
  assert.equal(ui.get('#adminAssetNext').disabled, false);
});

test('LUT pagination reaches records after 200 and disables next on last page', async () => {
  const ui = workspace(async url => pageResult(url, 201));
  ui.state.adminLutPage = 2;
  await ui.context.loadAdminLuts();
  assert.match(ui.get('#adminLutRows').innerHTML, /item-201</);
  assert.equal(ui.get('#adminLutNext').disabled, true);
  assert.equal(ui.get('#adminLutPrevious').disabled, false);
});

test('deleting the last item returns to the preceding page; empty lists remain on page one', async () => {
  const requests = [];
  const ui = workspace(async url => { requests.push(url); return pageResult(url, 200); });
  ui.state.adminAssetPage = 3;
  await ui.context.loadAdminAssets();
  assert.equal(ui.state.adminAssetPage, 2);
  assert.equal(requests.length, 2);
  assert.equal(ui.get('#adminAssetNext').disabled, true);
  const empty = workspace(async url => pageResult(url, 0));
  await empty.context.loadAdminAssets();
  assert.equal(empty.get('#adminAssetPrevious').disabled, true);
  assert.equal(empty.get('#adminAssetNext').disabled, true);
  assert.match(empty.get('#adminAssetPageInfo').textContent, /1 \/ 1/);
});

test('late responses cannot replace a newly selected recycled list', async () => {
  let finishOld;
  const ui = workspace(url => new URL(url, 'http://test').searchParams.get('state') === 'active'
    ? new Promise(resolve => { finishOld = () => resolve(pageResult(url, 20)); })
    : Promise.resolve(pageResult(url, 0)));
  const old = ui.context.loadAdminAssets();
  ui.state.adminAssetState = 'recycled';
  await ui.context.loadAdminAssets();
  finishOld();
  await old;
  assert.equal(ui.get('#adminAssetRows').innerHTML, '');
  assert.match(ui.get('#adminAssetPageInfo').textContent, /共 0 项/);
});

test('page controls are inside their panels and changing state resets the page', async () => {
  const html = fs.readFileSync(path.join(root, 'src/InternalAssetLibrary.Server/wwwroot/index.html'), 'utf8');
  for (const kind of ['Asset', 'Lut']) {
    const panelId = kind === 'Asset' ? 'adminAssetsPanel' : 'adminLutsPanel';
    const begin = html.indexOf('id="' + panelId + '"');
    const end = html.indexOf('</section>', begin);
    assert.ok(html.indexOf('id="admin' + kind + 'Next"', begin) < end);
  }
  const handlers = {};
  const buttons = {};
  const ui = workspace(async url => pageResult(url, 0));
  ui.context.$ = selector => ({
    addEventListener: (event, handler) => { handlers[selector] = handler; }
  });
  ui.context.$$ = () => [];
  ui.context.notify = () => {};
  vm.runInContext(source.slice(source.indexOf("$('#adminAssetStateTabs').addEventListener"),
    source.indexOf("$$('[data-admin-page]')")), ui.context);
  ui.state.adminAssetPage = 4;
  ui.state.adminLutPage = 3;
  handlers['#adminAssetStateTabs']({ target: { closest: () => ({ dataset: { state: 'recycled' } }) } });
  handlers['#adminLutStateTabs']({ target: { closest: () => ({ dataset: { state: 'recycled' } }) } });
  assert.equal(ui.state.adminAssetPage, 1);
  assert.equal(ui.state.adminLutPage, 1);
});
