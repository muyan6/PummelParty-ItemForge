import fs from 'node:fs/promises';
import path from 'node:path';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

const execFileAsync = promisify(execFile);

async function fileExists(target: string): Promise<boolean> {
  try {
    const stat = await fs.stat(target);
    return stat.isFile();
  } catch {
    return false;
  }
}

async function queryRegistrySteamPaths(): Promise<string[]> {
  if (process.platform !== 'win32') return [];
  const keys: Array<[string, string]> = [
    ['HKCU\\Software\\Valve\\Steam', 'SteamPath'],
    ['HKLM\\SOFTWARE\\WOW6432Node\\Valve\\Steam', 'InstallPath'],
    ['HKLM\\SOFTWARE\\Valve\\Steam', 'InstallPath'],
  ];
  const found: string[] = [];
  for (const [key, value] of keys) {
    try {
      const { stdout } = await execFileAsync('reg.exe', ['query', key, '/v', value], {
        timeout: 2500,
        windowsHide: true,
      });
      const match = stdout.match(/REG_(?:SZ|EXPAND_SZ)\s+(.+?)\r?$/m);
      if (match?.[1]) {
        found.push(path.resolve(match[1].trim()));
      }
    } catch {
      // Registry key may not exist on non-standard installations; continue scanning.
    }
  }
  return found;
}

export async function detectSteamPummelPartyDirs(): Promise<string[]> {
  const roots: string[] = [];
  const seenRoots = new Set<string>();
  const matches: string[] = [];
  const seenMatches = new Set<string>();

  const pushRoot = (candidate: string | undefined) => {
    if (!candidate || !candidate.trim()) return;
    const normalized = path.resolve(candidate.trim());
    const key = normalized.toLowerCase();
    if (!seenRoots.has(key)) {
      seenRoots.add(key);
      roots.push(normalized);
    }
  };

  for (const regPath of await queryRegistrySteamPaths()) pushRoot(regPath);
  if (process.env['ProgramFiles(x86)']) pushRoot(path.join(process.env['ProgramFiles(x86)'], 'Steam'));
  if (process.env.ProgramFiles) pushRoot(path.join(process.env.ProgramFiles, 'Steam'));

  if (process.platform === 'win32') {
    for (const drive of ['C', 'D', 'E', 'F', 'G', 'H']) {
      for (const rel of ['SteamLibrary', 'Steam', 'Games\\SteamLibrary', 'SteamGames']) {
        pushRoot(`${drive}:\\${rel}`);
      }
    }
  }

  for (let i = 0; i < roots.length; i++) {
    const root = roots[i];
    const gameCandidate = path.join(root, 'steamapps', 'common', 'Pummel Party');
    if (await fileExists(path.join(gameCandidate, 'PummelParty.exe'))) {
      const key = gameCandidate.toLowerCase();
      if (!seenMatches.has(key)) {
        seenMatches.add(key);
        matches.push(gameCandidate);
      }
    }

    const vdfPath = path.join(root, 'steamapps', 'libraryfolders.vdf');
    if (await fileExists(vdfPath)) {
      try {
        const text = await fs.readFile(vdfPath, 'utf8');
        const regex = /"(?:path|\d+)"\s*"((?:\\.|[^"\\])*)"/g;
        let m: RegExpExecArray | null;
        while ((m = regex.exec(text)) !== null) {
          const parsed = m[1].replace(/\\\\/g, '\\').replace(/\\"/g, '"');
          if (path.isAbsolute(parsed)) pushRoot(parsed);
        }
      } catch {
        // Ignore unreadable libraryfolders.vdf and keep scanning other roots.
      }
    }
  }

  return matches;
}

export async function isPummelPartyRunningInDir(gameRoot: string): Promise<boolean> {
  if (process.platform !== 'win32') return false;
  const prefix = path.resolve(gameRoot).toLowerCase().replace(/\\+$/, '') + '\\';
  try {
    const { stdout } = await execFileAsync(
      'powershell.exe',
      [
        '-NoLogo',
        '-NoProfile',
        '-NonInteractive',
        '-Command',
        "$p=@(Get-Process -Name 'PummelParty' -ErrorAction SilentlyContinue); foreach($x in $p){ try{$x.MainModule.FileName}catch{'UNKNOWN'} }",
      ],
      { timeout: 4000, windowsHide: true }
    );
    const lines = stdout
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter(Boolean);
    for (const line of lines) {
      if (line === 'UNKNOWN' || line.toLowerCase().startsWith(prefix)) return true;
    }
    return false;
  } catch {
    return false;
  }
}
