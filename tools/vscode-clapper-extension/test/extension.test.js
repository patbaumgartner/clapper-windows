'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { mock, test } = require('node:test');
const manifest = require('../package.json');
const { createFakeVscode, loadExtension } = require('./fake-vscode');
const { tempDir } = require('./temp-dir');

const DEBOUNCE_MS = 400;

function start(t, settings = {}) {
  mock.timers.enable({ apis: ['setTimeout', 'Date'], now: Date.UTC(2026, 11, 31, 20, 15, 3, 123) });
  const stagingDirectory = tempDir(t);
  const vscode = createFakeVscode({ stagingDirectory, ...settings });
  vscode.setFolders('/work/demo');
  const extension = loadExtension(vscode.api);
  const context = { subscriptions: [] };
  extension.activate(context);
  t.after(() => mock.timers.reset());

  return {
    vscode,
    context,
    settle: () => mock.timers.tick(DEBOUNCE_MS),
    async logged() {
      await extension.deactivate();
      const file = path.join(stagingDirectory, 'clapper-events.jsonl');
      return fs.existsSync(file) ? fs.readFileSync(file, 'utf8').trimEnd().split('\n').map((line) => JSON.parse(line)) : [];
    },
    async focused() {
      return (await this.logged()).filter((e) => e.kind === 'focus').map((e) => `${e.file}:${e.line}`);
    },
  };
}

test('logs nothing until started and nothing after being stopped', async (t) => {
  const { vscode, settle, logged } = start(t);
  assert.match(vscode.statusBarItem.text, /circle-outline/);
  vscode.openEditor('/work/demo/src/A.java', 1);
  settle();
  assert.deepEqual(await logged(), []);

  vscode.run('clapper.startLogging');
  settle();
  vscode.moveTo(7);
  settle();
  vscode.moveTo(9);
  vscode.run('clapper.stopLogging');
  settle();
  vscode.moveTo(12);
  settle();
  assert.deepEqual((await logged()).map((event) => event.line), [1, 7]);
});

test('writes the contract format for editor and line changes', async (t) => {
  const run = start(t, { logOnStartup: true });
  run.vscode.openEditor('/work/demo/src/OrderService.java', 44);
  run.settle();
  assert.deepEqual(await run.logged(), [
    { at: '2026-12-31T20:15:03.123Z', kind: 'focus', app: 'Code', file: 'src/OrderService.java', line: 44 },
  ]);
});

test('logs remote documents, skips virtual and excluded ones, hides outside directories', async (t) => {
  const run = start(t, { logOnStartup: true });
  for (const [file, scheme] of [
    ['/work/demo/a.js', 'vscode-remote'],
    ['Untitled-1', 'untitled'],
    ['/extension-output-1', 'output'],
    ['/work/demo/.env', 'file'],
    ['/home/me/client_secret.json', 'file'],
    ['/home/me/notes.txt', 'file'],
  ]) {
    run.vscode.openEditor(file, 1, scheme);
    run.settle();
  }
  assert.deepEqual(await run.focused(), ['a.js:1', 'notes.txt:1']);
});

test('changed exclusions apply at once and a malformed value falls back to the defaults', async (t) => {
  const run = start(t, { logOnStartup: true });
  run.vscode.openEditor('/work/demo/src/A.java', 1);
  run.vscode.configure('exclude', ['src/**']);
  run.settle();
  assert.deepEqual(await run.focused(), []);
  run.vscode.configure('exclude', 'oops');
  run.settle();
  run.vscode.openEditor('/work/demo/.env', 1);
  run.settle();
  assert.deepEqual(await run.focused(), ['src/A.java:1']);
});

test('marker commands work while logging is off', async (t) => {
  const run = start(t);
  run.vscode.api.window.showInputBox = async () => {
    mock.timers.tick(5000);
    return '  The build ';
  };
  await run.vscode.run('clapper.addChapterMarker');
  run.vscode.api.window.showInputBox = async () => undefined;
  await run.vscode.run('clapper.addChapterMarker');
  await run.vscode.run('clapper.markRetakeStart');
  await run.vscode.run('clapper.markRetakeEnd');
  assert.deepEqual(await run.logged(), [
    { at: '2026-12-31T20:15:03.123Z', kind: 'marker', label: 'chapter', text: 'The build' },
    { at: '2026-12-31T20:15:08.123Z', kind: 'marker', label: 'retake', text: 'start' },
    { at: '2026-12-31T20:15:08.123Z', kind: 'marker', label: 'retake', text: 'end' },
  ]);
});

test('the status bar item toggles logging', async (t) => {
  const { vscode } = start(t);
  assert.equal(vscode.statusBarItem.visible, true);
  vscode.run(vscode.statusBarItem.command);
  assert.match(vscode.statusBarItem.text, /record/);
  vscode.run(vscode.statusBarItem.command);
  assert.match(vscode.statusBarItem.text, /circle-outline/);
});

test('repeated write failures show one warning', async (t) => {
  const run = start(t, { logOnStartup: true, stagingDirectory: 'not/absolute' });
  for (const line of [1, 2, 3]) {
    run.vscode.openEditor('/work/demo/a.js', line);
    run.settle();
  }
  await run.vscode.run('clapper.markRetakeStart');
  assert.equal(run.vscode.warnings.length, 1);
});

test('every contributed command is registered, and everything is disposed', (t) => {
  const { vscode, context } = start(t);
  for (const { command } of manifest.contributes.commands) {
    assert.ok(vscode.commands.has(command), command);
  }
  context.subscriptions.forEach((subscription) => subscription.dispose());
  assert.equal(vscode.commands.size, 0);
  assert.deepEqual(Object.values(vscode.listeners).flat(), []);
});
