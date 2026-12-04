import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

export const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const project = join(repoRoot, 'Parrot.Mobile', 'Parrot.Mobile.csproj');
const guard = join(repoRoot, 'tools', 'mobile', 'ReadOnlyDesignTokens.targets');
const runtimeForAbi = new Map([
  ['arm64-v8a', 'android-arm64'], ['armeabi-v7a', 'android-arm'],
  ['x86_64', 'android-x64'], ['x86', 'android-x86'],
]);
const protectedFiles = [
  'Parrot.SharedCompnents/wwwroot/css/tokens.css',
  'Parrot.SharedCompnents/DesignSystem/TextStyle.g.cs',
];

export function parseDevices(output) {
  return output.split(/\r?\n/).map(line => line.trim()).filter(Boolean).flatMap(line => {
    const match = /^(\S+)\s+device(?:\s+(.*))?$/.exec(line);
    if (!match || match[1] === 'List') return [];
    const model = /(?:^|\s)model:(\S+)/.exec(match[2] ?? '')?.[1] ?? 'Android device';
    return [{ id: match[1], model: model.replaceAll('_', ' ') }];
  });
}

export function selectDevice(devices, requested) {
  const selected = requested ? devices.filter(device => device.id === requested) : devices;
  if (selected.length !== 1) {
    throw new Error(requested
      ? 'The selected Android device is not connected and authorised.'
      : 'Connect one authorised Android device, or select one with --device <id>.');
  }
  return selected[0];
}

export function androidRuntime(abi) {
  const runtime = runtimeForAbi.get(abi.trim());
  if (!runtime) throw new Error('The connected device has an unsupported CPU architecture.');
  return runtime;
}

export function buildPlan({ platform = 'android', host = process.platform, arch = process.arch,
  runtime, root = repoRoot, source, noRestore = false } = {}) {
  if (!['android', 'ios'].includes(platform)) throw new Error('Choose android or ios.');
  if (platform === 'ios' && host !== 'darwin') throw new Error('iOS builds require a Mac with compatible Xcode and the MAUI iOS workload.');
  const selectedRuntime = runtime ?? (platform === 'android' ? 'android-arm64'
    : arch === 'arm64' ? 'iossimulator-arm64' : 'iossimulator-x64');
  const allowed = platform === 'android' ? [...runtimeForAbi.values()]
    : ['ios-arm64', 'iossimulator-arm64', 'iossimulator-x64'];
  if (!allowed.includes(selectedRuntime)) throw new Error('The runtime does not match the selected mobile platform.');
  const framework = `net10.0-${platform}`;
  const output = join(root, 'artifacts', 'mobile', platform);
  const args = ['build', join(root, 'Parrot.Mobile', 'Parrot.Mobile.csproj'),
    '--configuration', 'Debug', '--framework', framework, '--nologo', '--verbosity', 'minimal',
    '--artifacts-path', output,
    `--property:MobileBuildFramework=${framework}`,
    `--property:DirectoryBuildTargetsPath=${join(root, 'tools', 'mobile', 'ReadOnlyDesignTokens.targets')}`,
    `--property:RuntimeIdentifier=${selectedRuntime}`];
  if (platform === 'android') args.push('--property:EmbedAssembliesIntoApk=true');
  if (source) {
    const sourceUrl = new URL(source);
    if (sourceUrl.protocol !== 'https:') throw new Error('The optional package source must use HTTPS.');
    if (sourceUrl.username || sourceUrl.password) throw new Error('Do not put credentials in a package-feed URL.');
    args.push('--source', source);
  }
  if (noRestore) args.push('--no-restore');
  return { args, output, framework, runtime: selectedRuntime };
}

export function iosRunArgs(plan, device) {
  if (plan.framework !== 'net10.0-ios') throw new Error('The iOS run plan must use the iOS target.');
  const args = ['run', '--project', project, '--configuration', 'Debug',
    '--framework', plan.framework, '--runtime', plan.runtime,
    '--no-build', '--no-restore', '--artifacts-path', plan.output,
    ...plan.args.filter(arg => arg.startsWith('--property:'))];
  if (device) args.push('--device', device);
  return args;
}

function run(command, args, { capture = false, env = process.env } = {}) {
  const result = spawnSync(command, args, { cwd: repoRoot, env, windowsHide: true,
    encoding: 'utf8', stdio: capture ? 'pipe' : 'inherit' });
  if (result.error) throw new Error(`Unable to run ${command}: ${result.error.message}`);
  if (result.status !== 0) throw new Error(capture
    ? `${command} failed: ${(result.stderr || result.stdout || '').trim()}`
    : 'The mobile command failed. No uninstall or data reset will be attempted.');
  return result.stdout?.trim() ?? '';
}

function androidTools() {
  const local = process.env.LOCALAPPDATA;
  const sdk = process.env.ANDROID_HOME || process.env.ANDROID_SDK_ROOT
    || (process.platform === 'win32' && local ? join(local, 'Android', 'Sdk')
      : join(homedir(), 'Library', 'Android', 'sdk'));
  let java = process.env.JAVA_HOME;
  if (!java && local) {
    const localJava = join(local, 'yara-dev', 'java');
    const candidates = existsSync(localJava) ? readdirSync(localJava)
      .map(name => join(localJava, name)).filter(path => existsSync(join(path, 'bin', 'javac.exe'))) : [];
    if (candidates.length === 1) java = candidates[0];
  }
  const adb = join(sdk, 'platform-tools', process.platform === 'win32' ? 'adb.exe' : 'adb');
  const compiler = java && join(java, 'bin', process.platform === 'win32' ? 'javac.exe' : 'javac');
  if (!existsSync(adb)) throw new Error('Android SDK not found. Set ANDROID_HOME to the installed SDK folder.');
  if (!compiler || !existsSync(compiler)) throw new Error('JDK not found. Set JAVA_HOME to the compatible installed JDK.');
  return { sdk, java, adb };
}

function fingerprints() {
  return protectedFiles.map(path => createHash('sha256').update(readFileSync(join(repoRoot, path))).digest('hex'));
}

function build(options, tools) {
  if (!existsSync(guard)) throw new Error('The read-only Figma build guard is missing.');
  const before = fingerprints();
  const plan = buildPlan(options);
  const env = { ...process.env, ...(tools ? { AndroidSdkDirectory: tools.sdk, JavaSdkDirectory: tools.java } : {}) };
  try { run('dotnet', plan.args, { env }); }
  finally {
    if (JSON.stringify(before) !== JSON.stringify(fingerprints())) {
      throw new Error('A protected design-system output changed. Stop and review it; no files were automatically reverted.');
    }
  }
  console.log(`Debug build ready: ${plan.output}`);
  return plan;
}

function installAndOpen(plan, tools, device) {
  const baseId = /<ApplicationId>([^<]+)<\/ApplicationId>/.exec(readFileSync(project, 'utf8'))?.[1];
  const appId = baseId;
  if (!appId || !/^[A-Za-z]\w*(?:\.[A-Za-z]\w*)+$/.test(appId)) throw new Error('Review the mobile application identifier before deploying.');
  const apk = join(plan.output, 'bin', 'Parrot.Mobile', `debug_${plan.framework}_${plan.runtime}`, `${appId}-Signed.apk`);
  if (!existsSync(apk)) throw new Error('The expected signed Debug APK was not produced.');
  const buildTools = readdirSync(join(tools.sdk, 'build-tools')).sort((a, b) => b.localeCompare(a, undefined, { numeric: true }));
  const aapt = buildTools.map(version => join(tools.sdk, 'build-tools', version, process.platform === 'win32' ? 'aapt2.exe' : 'aapt2')).find(existsSync);
  if (!aapt) throw new Error('Android build tools are missing.');
  const badging = run(aapt, ['dump', 'badging', apk], { capture: true });
  const packageId = /^package: name='([^']+)'/m.exec(badging)?.[1];
  const activity = /^launchable-activity: name='([^']+)'/m.exec(badging)?.[1];
  if (packageId !== appId || !activity) throw new Error('The APK identity or launcher did not match the mobile project.');
  const adb = args => run(tools.adb, ['-s', device.id, ...args], { capture: true });
  const info = adb(['shell', 'dumpsys', 'package', appId]);
  if (/Package \[/.test(info) && !/\bDEBUGGABLE\b/.test(info)) throw new Error('A non-debug app already uses this identifier. It will not be replaced.');
  console.log(`Installing the local Debug app on ${device.model}; app data will not be cleared.`);
  adb(['install', '-r', apk]);
  adb(['shell', 'am', 'start', '-W', '-n', `${appId}/${activity}`]);
  console.log('App launch requested. If Android is still completing its update, open yára from the phone launcher.');
}

export function parseArgs(args) {
  const [command = 'help', platform = 'android', ...flags] = args;
  const options = { command, platform };
  while (flags.length) {
    const flag = flags.shift();
    if (flag === '--no-restore') { options.noRestore = true; continue; }
    const key = { '--device': 'device', '--runtime': 'runtime', '--source': 'source' }[flag];
    const value = flags.shift();
    if (!key || !value || value.startsWith('--')) throw new Error('Unknown or incomplete mobile option.');
    options[key] = value;
  }
  return options;
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  if (!['doctor', 'build', 'run'].includes(options.command)) {
    console.log('Mobile setup: node tools/mobile.mjs doctor | build android | run android | build ios | run ios');
    console.log("Optional: --device <id> --runtime <runtime> --source <https-feed> --no-restore");
    return;
  }
  if (!['android', 'ios'].includes(options.platform)) throw new Error('Choose android or ios.');
  console.log(`.NET SDK: ${run('dotnet', ['--version'], { capture: true })}`);
  if (options.platform === 'ios') {
    if (process.platform !== 'darwin') throw new Error('Shared iOS source is prepared here. Build on a Mac after installing compatible Xcode and maui-ios.');
    run('xcodebuild', ['-version']);
    if (options.command === 'doctor') { run('dotnet', ['workload', 'list']); return; }
    if (options.runtime === 'ios-arm64' && readFileSync(project, 'utf8').includes('<ApplicationId>com.companyname.')) {
      throw new Error('Before a physical iPhone build, choose the company-owned bundle ID and configure Apple development signing on the Mac.');
    }
    const plan = build(options);
    if (options.command === 'run') run('dotnet', iosRunArgs(plan, options.device));
    return;
  }
  const tools = androidTools();
  const devices = parseDevices(run(tools.adb, ['devices', '-l'], { capture: true }));
  if (options.command === 'doctor') {
    run('dotnet', ['workload', 'list']);
    console.log(`Android SDK: ${tools.sdk}\nJDK: ${tools.java}`);
    console.log(`Authorised Android devices: ${devices.length}${devices.length ? ` (${devices.map(d => d.model).join(', ')})` : ''}`);
    console.log('This is a tool check, not Android/iOS product-flow certification.');
    return;
  }
  const device = options.command === 'run' ? selectDevice(devices, options.device) : null;
  if (device) {
    const abi = run(tools.adb, ['-s', device.id, 'shell', 'getprop', 'ro.product.cpu.abi'], { capture: true });
    const detectedRuntime = androidRuntime(abi);
    if (options.runtime && options.runtime !== detectedRuntime) throw new Error('The requested runtime does not match the selected phone.');
    options.runtime = detectedRuntime;
  }
  const plan = build(options, tools);
  if (device) installAndOpen(plan, tools, device);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try { main(); }
  catch (error) { console.error(error.message); process.exitCode = 1; }
}
