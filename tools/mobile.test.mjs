import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { androidRuntime, buildPlan, iosRunArgs, parseArgs, parseDevices, repoRoot, selectDevice } from './mobile.mjs';

test('only authorised Android devices are selectable', () => {
  const devices = parseDevices('List of devices attached\nphone device product:panther model:Pixel_7\nlocked unauthorized\noff offline\n');
  assert.deepEqual(devices, [{ id: 'phone', model: 'Pixel 7' }]);
  assert.equal(selectDevice(devices).id, 'phone');
  assert.throws(() => selectDevice([]), /Connect one/);
  assert.throws(() => selectDevice([...devices, { id: 'second' }]), /Connect one/);
  assert.throws(() => selectDevice(devices, 'locked'), /not connected/);
});

test('physical phone and emulator CPU types use matching Android runtimes', () => {
  assert.equal(androidRuntime('arm64-v8a\n'), 'android-arm64');
  assert.equal(androidRuntime('armeabi-v7a'), 'android-arm');
  assert.equal(androidRuntime('x86_64'), 'android-x64');
  assert.equal(androidRuntime('x86'), 'android-x86');
  assert.throws(() => androidRuntime('unknown'), /unsupported CPU/);
});

test('Android builds are Debug-only, isolated, and preserve the shared-library target', () => {
  const plan = buildPlan();
  assert.ok(plan.args.includes('Debug'));
  assert.ok(plan.args.includes('--property:MobileBuildFramework=net10.0-android'));
  assert.ok(plan.args.some(arg => arg.endsWith('ReadOnlyDesignTokens.targets')));
  assert.ok(plan.args.includes('--property:EmbedAssembliesIntoApk=true'));
  assert.ok(plan.args.every(arg => !arg.includes('TargetFrameworks=')));
  assert.ok(plan.output.endsWith(join('artifacts', 'mobile', 'android')));
  assert.equal(plan.runtime, 'android-arm64');
});

test('iOS shares the project and supports Intel/Apple Silicon simulators and device builds on Mac', () => {
  for (const [arch, runtime] of [['arm64', 'iossimulator-arm64'], ['x64', 'iossimulator-x64']]) {
    const plan = buildPlan({ platform: 'ios', host: 'darwin', arch });
    assert.equal(plan.runtime, runtime);
    assert.equal(plan.framework, 'net10.0-ios');
    assert.ok(plan.args.includes(join(repoRoot, 'Parrot.Mobile', 'Parrot.Mobile.csproj')));
  }
  assert.equal(buildPlan({ platform: 'ios', host: 'darwin', runtime: 'ios-arm64' }).runtime, 'ios-arm64');
  assert.throws(() => buildPlan({ platform: 'ios', host: 'win32' }), /require a Mac/);
});

test('invalid platform/runtime combinations and insecure feeds fail before a build', () => {
  assert.throws(() => buildPlan({ platform: 'watchos' }), /Choose android or ios/);
  assert.throws(() => buildPlan({ runtime: 'ios-arm64' }), /does not match/);
  assert.throws(() => buildPlan({ source: 'http://example.test/feed' }), /HTTPS/);
  assert.throws(() => buildPlan({ source: 'https://user:secret@example.test/feed' }), /credentials/);
  assert.ok(buildPlan({ source: 'https://example.test/feed', noRestore: true }).args.includes('--no-restore'));
});

test('iOS run uses the same built app and explicit device, without inventing signing settings', () => {
  const plan = buildPlan({ platform: 'ios', host: 'darwin', runtime: 'ios-arm64' });
  const args = iosRunArgs(plan, 'test-device');
  assert.equal(args[0], 'run');
  assert.ok(args.includes('--no-build'));
  assert.ok(args.includes('--no-restore'));
  assert.ok(args.includes('test-device'));
  assert.ok(args.every(arg => !arg.includes('Codesign') && !arg.includes('Provision')));
  assert.throws(() => iosRunArgs(buildPlan()), /iOS target/);
});

test('CLI options are explicit and do not silently accept unsupported settings', () => {
  assert.deepEqual(parseArgs(['run', 'android', '--device', 'phone', '--no-restore']),
    { command: 'run', platform: 'android', device: 'phone', noRestore: true });
  assert.throws(() => parseArgs(['build', 'android', '--runtime']), /incomplete/);
  assert.throws(() => parseArgs(['build', 'android', '--release']), /incomplete/);
});

test('every shared navigation destination has a native placeholder route', () => {
  const routes = readFileSync(join(repoRoot, 'Parrot.Mobile/AppHost/MobileRoutes.cs'), 'utf8');
  const routeValues = [...routes.matchAll(/public const string (\w+) = "([^"]+)";/g)];
  const map = readFileSync(join(repoRoot, 'Parrot.SharedCompnents/Layout/NavMap.cs'), 'utf8');
  const navPaths = [...map.matchAll(/new\("(\/dashboard[^\"]*)"/g)].map(match => match[1]);
  // The app has more pages than the menu (sign-in, details, imports), so check the menu is covered, not that they match.
  const routePaths = new Set(routeValues.map(match => match[2]));
  // Tools are connected on the web only; the phone switches them per agent and has no Tools page.
  // The Wallet is web-only too until the phone has its own (it came with the web's checkout, 4 December 2026).
  const webOnly = new Map([['Tools', '/dashboard/tools'], ['Wallet', '/dashboard/wallet']]);
  assert.deepEqual(navPaths.filter(path => !routePaths.has(path) && ![...webOnly.values()].includes(path)), []);
  const featureRoot = join(repoRoot, 'Parrot.Mobile/Components/Features');
  const pages = readdirSync(featureRoot).flatMap(feature => readdirSync(join(featureRoot, feature))
    .filter(file => file.endsWith('.razor')).map(file => readFileSync(join(featureRoot, feature, file), 'utf8')));
  for (const [, name] of routeValues.filter(([, name]) => !webOnly.has(name))) {
    assert.equal(pages.filter(page => page.includes(`[Route(MobileRoutes.${name})]`)).length, 1, name);
  }
});

test('mobile host uses the approved brand and keeps platform-specific entry points', () => {
  const csproj = readFileSync(join(repoRoot, 'Parrot.Mobile/Parrot.Mobile.csproj'), 'utf8');
  assert.ok(csproj.includes('<ApplicationTitle>yára</ApplicationTitle>'));
  assert.ok(csproj.includes("== 'ios'\">16.4</SupportedOSPlatformVersion>"));
  assert.ok(csproj.includes('net10.0-android'));
  assert.ok(csproj.includes('net10.0-ios'));
  assert.ok(!csproj.includes('Parrot.Web.csproj'));
  for (const platform of ['Android', 'iOS']) assert.ok(existsSync(join(repoRoot, 'Parrot.Mobile/Platforms', platform)));
  const plist = readFileSync(join(repoRoot, 'Parrot.Mobile/Platforms/iOS/Info.plist'), 'utf8');
  const devices = /<key>UIDeviceFamily<\/key>\s*<array>([\s\S]*?)<\/array>/.exec(plist)?.[1];
  assert.match(devices, /<integer>1<\/integer>/);
  assert.ok(!devices.includes('<integer>2</integer>'), 'iPad is outside the approved phone-only v1');
  assert.ok(!plist.includes('UIInterfaceOrientationLandscape'));
});

test('native viewport permits accessibility zoom and has no experimental Hot Reload hook', () => {
  const html = readFileSync(join(repoRoot, 'Parrot.Mobile/wwwroot/index.html'), 'utf8');
  assert.ok(!html.includes('user-scalable=no'));
  assert.ok(!html.includes('maximum-scale=1.0'));
  const guard = readFileSync(join(repoRoot, 'tools/mobile/ReadOnlyDesignTokens.targets'), 'utf8');
  assert.ok(guard.includes('<Target Name="BuildDesignTokens" />'));
  assert.ok(!guard.includes('STARTUP_HOOKS'));
  assert.ok(!guard.includes('HotReloadTest'));
});
