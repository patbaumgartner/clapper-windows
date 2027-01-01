'use strict';

const assert = require('node:assert/strict');
const { beforeEach, mock, test } = require('node:test');
const { FocusTracker } = require('../lib/focus-tracker');

let reports;
let tracker;

beforeEach(() => {
  mock.timers.reset();
  mock.timers.enable({ apis: ['setTimeout', 'Date'], now: 0 });
  reports = [];
  tracker = new FocusTracker(({ file, line }, at) => reports.push(`${file}:${line}@${at.getTime()}`), 400);
});

test('reports only the position the cursor settles on, with its arrival time', () => {
  tracker.observe({ file: 'a', line: 1 });
  mock.timers.tick(300);
  tracker.observe({ file: 'a', line: 2 });
  mock.timers.tick(399);
  assert.deepEqual(reports, []);
  mock.timers.tick(1);
  assert.deepEqual(reports, ['a:2@300']);
});

test('continuous activity on one line does not postpone the report', () => {
  for (let i = 0; i < 5; i++) {
    tracker.observe({ file: 'a', line: 1 });
    mock.timers.tick(100);
  }
  assert.deepEqual(reports, ['a:1@0']);
});

test('does not repeat a position after a short detour', () => {
  tracker.observe({ file: 'a', line: 1 });
  mock.timers.tick(400);
  tracker.observe({ file: 'a', line: 2 });
  mock.timers.tick(100);
  tracker.observe({ file: 'a', line: 1 });
  mock.timers.tick(1000);
  assert.deepEqual(reports, ['a:1@0']);
});

test('moving to a document that must not be logged drops the pending position', () => {
  tracker.observe({ file: 'a', line: 1 });
  tracker.observe(undefined);
  mock.timers.tick(1000);
  assert.deepEqual(reports, []);
});

test('reset drops the pending position and allows the last one again', () => {
  tracker.observe({ file: 'a', line: 1 });
  mock.timers.tick(400);
  tracker.observe({ file: 'a', line: 2 });
  tracker.reset();
  mock.timers.tick(1000);
  tracker.observe({ file: 'a', line: 1 });
  mock.timers.tick(400);
  assert.deepEqual(reports, ['a:1@0', 'a:1@1400']);
});
