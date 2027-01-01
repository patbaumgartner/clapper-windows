'use strict';

const Module = require('node:module');
const manifest = require('../package.json');

const properties = manifest.contributes.configuration.properties;

/** Only what extension.js uses. Settings default to the values declared in package.json. */
function createFakeVscode(overrides = {}) {
  const settings = { ...overrides };
  const commands = new Map();
  const listeners = { editor: [], selection: [], configuration: [] };
  const warnings = [];
  const statusBarItem = { text: '', tooltip: '', visible: false, show() { this.visible = true; }, dispose() {} };
  let folders = [];
  const defaultOf = (key) => properties[`clapper.${key}`].default;
  const subscribe = (name) => (listener) => {
    listeners[name].push(listener);
    return { dispose: () => listeners[name].splice(listeners[name].indexOf(listener), 1) };
  };

  const api = {
    StatusBarAlignment: { Left: 1, Right: 2 },
    commands: {
      registerCommand(id, handler) {
        commands.set(id, handler);
        return { dispose: () => commands.delete(id) };
      },
    },
    window: {
      activeTextEditor: undefined,
      createStatusBarItem: () => statusBarItem,
      showWarningMessage: async (message) => void warnings.push(message),
      showInputBox: async () => undefined,
      setStatusBarMessage: () => ({ dispose() {} }),
      onDidChangeActiveTextEditor: subscribe('editor'),
      onDidChangeTextEditorSelection: subscribe('selection'),
    },
    workspace: {
      getConfiguration: () => ({
        get: (key) => settings[key] ?? defaultOf(key),
        inspect: (key) => ({ defaultValue: defaultOf(key) }),
      }),
      getWorkspaceFolder: (uri) => folders.find((folder) => uri.path.startsWith(`${folder.uri.path}/`)),
      onDidChangeConfiguration: subscribe('configuration'),
    },
  };

  return {
    api,
    commands,
    listeners,
    statusBarItem,
    warnings,
    setFolders: (...paths) => { folders = paths.map((path) => ({ uri: { scheme: 'file', path } })); },
    run: (id) => commands.get(id)(),
    /** @param {number} line 1-based, as shown in the editor */
    openEditor(path, line, scheme = 'file') {
      api.window.activeTextEditor = { document: { uri: { scheme, path } }, selection: { active: { line: line - 1 } } };
      listeners.editor.forEach((listener) => listener(api.window.activeTextEditor));
    },
    moveTo(line) {
      api.window.activeTextEditor.selection = { active: { line: line - 1 } };
      listeners.selection.forEach((listener) => listener({ textEditor: api.window.activeTextEditor }));
    },
    configure(key, value) {
      settings[key] = value;
      listeners.configuration.forEach((listener) =>
        listener({ affectsConfiguration: (name) => name === `clapper.${key}` }));
    },
  };
}

/** Loads a fresh extension.js that sees `api` as the `vscode` module. */
function loadExtension(api) {
  const originalLoad = Module._load;
  Module._load = (request, ...rest) => (request === 'vscode' ? api : originalLoad(request, ...rest));
  try {
    delete require.cache[require.resolve('../extension.js')];
    return require('../extension.js');
  } finally {
    Module._load = originalLoad;
  }
}

module.exports = { createFakeVscode, loadExtension };
