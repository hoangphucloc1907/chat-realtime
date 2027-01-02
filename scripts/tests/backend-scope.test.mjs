// Proves which backend tests the Stop hook chooses, on the real files: a rule that no longer fits any file fails here.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import path from 'node:path';
import { test } from 'node:test';
import { findCommands, findScope, rules } from '../../.claude/hooks/backend-scope.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const files = execFileSync('git', ['ls-files'], { cwd: root, encoding: 'utf8' }).split('\n');
const tests = 'tests/ChatCore.IntegrationTests/';
const messaging = 'src/Modules/Messaging/ChatCore.Messaging/';
const scope = (...changed) => findScope(root, changed);

test('every path and every test of the table exists', () => {
  const testFiles = files
    .filter((file) => file.startsWith(tests))
    .map((file) => file.slice(tests.length));
  // Each alternative by itself: /^(a|b)/ still fits when b is gone.
  const split = ({ source }) => {
    const [, before, list, after] = /^(.*?)\(([^()]*\|[^()]*)\)(.*)$/.exec(source) ?? [];
    return list
      ? list.split('|').map((item) => new RegExp(before + item + after))
      : [RegExp(source)];
  };
  for (const rule of rules) {
    assert.ok(
      files.some((file) => rule.paths.test(file)),
      `${rule.paths}`,
    );
    for (const pattern of [rule.files, rule.common?.files].filter(Boolean).flatMap(split))
      assert.ok(
        testFiles.some((file) => pattern.test(file)),
        `${pattern}`,
      );
    for (const project of rule.common?.projects ?? [])
      assert.ok(files.includes(`tests/${project}/${project}.csproj`), project);
  }
});

test('the message core, security, shared code and unknown files run every test', () => {
  for (const file of [
    `${messaging}Application/SendMessageHandler.cs`,
    `${messaging}Application/ReadInboxHandler.cs`, // Its views are in the frames of the fan-out.
    `${messaging}MessagingModule.cs`,
    'src/Modules/Realtime/ChatCore.Realtime/Application/ConnectionHandler.cs',
    'src/Modules/Identity/ChatCore.Identity/Application/SignInHandler.cs',
    'src/Modules/Media/ChatCore.Media.Contracts/IAttachmentQuery.cs',
    'src/Modules/Media/ChatCore.Media/ChatCore.Media.csproj',
    'src/Platform/ChatCore.Platform/Outbox/OutboxRelay.cs',
    'src/ChatCore.Host/appsettings.json',
    'migrations/0019_conversation_settings.sql',
    'deploy/postgres/init.sql',
    'Directory.Packages.props',
    `${tests}Cluster.cs`,
    `${tests}Groups.cs`, // Only extension methods.
    `${tests}ObjectStorageFixture.cs`,
    `${tests}NoLongerThere.cs`,
    `${tests}packages.lock.json`,
    'src/Modules/Unheard/ChatCore.Unheard/New.cs',
  ]) {
    assert.ok(scope(file).all, file);
    assert.ok(scope(`${tests}AT_FR028_Mute.cs`, file).all, `${file} with another one`);
  }
});

test('a test file needs its classes, and those that use it', () => {
  assert.deepEqual(scope(`${tests}AT_FR028_Mute.cs`), { classes: ['AT_FR028_Mute'], projects: [] });
  const users = scope(`${tests}Pictures.cs`).classes;
  for (const name of ['AT_FR044_Attachments', 'FR043_ImageProcessingTests'])
    assert.ok(users.includes(name), name);
  assert.ok(!users.includes('AT_FR028_Mute'));
  // Hiding.HideAsync is an extension method: its class is not named where it is used.
  assert.ok(scope(`${tests}AT_FR063_HideStatus.cs`).classes.includes('AT_FR062_Presence'));
  assert.deepEqual(scope('tests/ChatCore.Host.Tests/LogTests.cs'), {
    classes: [],
    projects: ['ChatCore.Host.Tests'],
  });
});

test('a module needs its tests, security, the contract and the architecture', () => {
  const { classes, projects } = scope(
    'src/Modules/Notification/ChatCore.Notification/Domain/PushHosts.cs',
  );
  for (const name of [
    'AT_FR080_PushSubscriptions',
    'AT_FR080_EndedSessions',
    'AT_FR081_Pushes',
    'BR020_PushRulesTests',
    'ContractTests',
    'SEC070_AccessTokenTests',
    'SEC_QS012_NegativeAuthorization',
    'SEC_QS012_OtherPeoplesPasswords',
    'SEC_QS013_RefreshTokens',
    'SEC_TH13_RealtimeTickets',
  ])
    assert.ok(classes.includes(name), name);
  assert.ok(!classes.includes('AT_FR028_Mute'));
  assert.deepEqual(projects, ['ChatCore.ArchitectureTests', 'ChatCore.Host.Tests']);
  const both = scope(
    'src/Modules/Notification/ChatCore.Notification/Domain/PushHosts.cs',
    `${messaging}Application/UpdateSettingsHandler.cs`,
  ).classes;
  assert.ok(both.includes('AT_FR080_PushSubscriptions') && both.includes('AT_FR028_Mute'));
});

test('load tests start nothing, and the longest command fits into cmd.exe', () => {
  assert.deepEqual(findCommands(scope('tests/Load/load.js')), []);
  const modules = files.filter((file) =>
    /^src\/Modules\/(Presence|Media|Notification|Analytics)\/ChatCore\.\w+\/.*\.cs$/.test(file),
  );
  for (const command of findCommands(scope(...modules)).flat())
    assert.ok(command.length < 8000, `${command.length}`);
});
