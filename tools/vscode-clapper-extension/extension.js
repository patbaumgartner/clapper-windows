// @ts-check
'use strict';

const vscode = require('vscode');
const { focusEvent, isLoggable, markerEvent, toLoggedFile } = require('./lib/events');
const { createExclusion } = require('./lib/exclusion');
const { FocusTracker } = require('./lib/focus-tracker');
const { resolveStagingFile, StagingWriter } = require('./lib/staging');

const TOGGLE_COMMAND = 'clapper.toggleLogging';
const CONFIRMATION_MS = 2000;

/** @type {StagingWriter | undefined} */
let writer;

function settings() {
  return vscode.workspace.getConfiguration('clapper');
}

function readExclusion() {
  const globs = settings().get('exclude');
  const isValid = Array.isArray(globs) && globs.every((glob) => typeof glob === 'string');
  // A malformed setting must not switch the privacy filter off.
  return createExclusion(isValid ? globs : settings().inspect('exclude')?.defaultValue ?? ['**']);
}

/** @param {Error} error */
function warnAboutFailedWrite(error) {
  void vscode.window.showWarningMessage(
    `Clapper could not write its event log (${error.message}). Events are being lost; this is only shown once.`,
  );
}

/** @param {vscode.ExtensionContext} context */
function activate(context) {
  const stagingWriter = new StagingWriter(
    () => resolveStagingFile(settings().get('stagingDirectory')),
    warnAboutFailedWrite,
  );
  writer = stagingWriter;

  const tracker = new FocusTracker((position, at) => {
    void stagingWriter.append(focusEvent(at, position.file, position.line));
  });
  const statusBarItem = vscode.window.createStatusBarItem('clapper.logging', vscode.StatusBarAlignment.Right);
  statusBarItem.name = 'Clapper';
  statusBarItem.command = TOGGLE_COMMAND;

  let isExcluded = readExclusion();
  let isLogging = false;

  /** @param {vscode.TextEditor | undefined} editor */
  function positionOf(editor) {
    const uri = editor?.document.uri;
    if (!editor || !uri || !isLoggable(uri)) {
      return undefined;
    }
    const file = toLoggedFile(uri, vscode.workspace.getWorkspaceFolder(uri)?.uri);
    return isExcluded(file, uri.path) ? undefined : { file, line: editor.selection.active.line + 1 };
  }

  function observeActiveEditor() {
    if (isLogging) {
      tracker.observe(positionOf(vscode.window.activeTextEditor));
    }
  }

  /** @param {boolean} on */
  function setLogging(on) {
    if (on !== isLogging) {
      isLogging = on;
      tracker.reset();
      observeActiveEditor();
    }
    statusBarItem.text = isLogging ? '$(record) Clapper' : '$(circle-outline) Clapper';
    statusBarItem.tooltip = isLogging
      ? 'Clapper is logging the active file and line. Click to stop.'
      : 'Clapper logging is off. Click to start.';
  }

  /**
   * @param {ReturnType<typeof markerEvent>} event
   * @param {string} confirmation
   */
  async function addMarker(event, confirmation) {
    if (await stagingWriter.append(event)) {
      vscode.window.setStatusBarMessage(confirmation, CONFIRMATION_MS);
    }
  }

  async function addChapterMarker() {
    // The chapter starts when the command is invoked, not when the title has been typed.
    const at = new Date();
    const title = await vscode.window.showInputBox({ title: 'Clapper: Add Chapter Marker', prompt: 'Chapter title' });
    if (title?.trim()) {
      await addMarker(markerEvent(at, 'chapter', title.trim()), 'Clapper: chapter marked');
    }
  }

  context.subscriptions.push(
    statusBarItem,
    { dispose: () => tracker.reset() },
    vscode.commands.registerCommand('clapper.startLogging', () => setLogging(true)),
    vscode.commands.registerCommand('clapper.stopLogging', () => setLogging(false)),
    vscode.commands.registerCommand(TOGGLE_COMMAND, () => setLogging(!isLogging)),
    vscode.commands.registerCommand('clapper.addChapterMarker', addChapterMarker),
    vscode.commands.registerCommand('clapper.markRetakeStart', () =>
      addMarker(markerEvent(new Date(), 'retake', 'start'), 'Clapper: retake start marked')),
    vscode.commands.registerCommand('clapper.markRetakeEnd', () =>
      addMarker(markerEvent(new Date(), 'retake', 'end'), 'Clapper: retake end marked')),
    vscode.window.onDidChangeActiveTextEditor(observeActiveEditor),
    vscode.window.onDidChangeTextEditorSelection(observeActiveEditor),
    vscode.workspace.onDidChangeConfiguration((change) => {
      if (change.affectsConfiguration('clapper.exclude')) {
        isExcluded = readExclusion();
        observeActiveEditor();
      }
    }),
  );

  setLogging(settings().get('logOnStartup') === true);
  statusBarItem.show();
}

/** @returns {Promise<void> | undefined} lets VS Code wait for writes that are still in flight */
function deactivate() {
  return writer?.flush();
}

module.exports = { activate, deactivate };
