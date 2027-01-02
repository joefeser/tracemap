import { createHash } from 'node:crypto';

export const MAX_SAFE_INT = Number.MAX_SAFE_INTEGER;

export function ordinalCompare(a, b) {
  const left = a == null ? '' : String(a);
  const right = b == null ? '' : String(b);
  if (left < right) return -1;
  if (left > right) return 1;
  return 0;
}

export function sha256Hex(input) {
  return createHash('sha256').update(input).digest('hex');
}

const utf8FatalDecoder = new TextDecoder('utf-8', { fatal: true });

export function decodeStrictUtf8(buffer, label = 'input') {
  let text;
  try {
    text = utf8FatalDecoder.decode(buffer);
  } catch (error) {
    throw new Error(`${label}: invalid UTF-8 (${error.message})`);
  }
  if (text.length > 0 && text.charCodeAt(0) === 0xfeff) {
    text = text.slice(1);
  }
  return text;
}

/**
 * Strict RFC 8259 JSON parser that rejects duplicate object keys at every depth,
 * rejects trailing garbage, and enforces a maximum nesting depth.
 */
export function parseStrictJson(text, label = 'json', { maxDepth = 64 } = {}) {
  if (typeof text !== 'string') {
    throw new Error(`${label}: expected string input.`);
  }
  const length = text.length;
  let index = 0;

  function skipWs() {
    while (index < length) {
      const code = text.charCodeAt(index);
      if (code === 0x20 || code === 0x09 || code === 0x0a || code === 0x0d) {
        index += 1;
      } else {
        break;
      }
    }
  }

  function fail(message, path = '$') {
    throw new Error(`${label} (${path} at offset ${index}): ${message}`);
  }

  function parseString(path) {
    if (text.charCodeAt(index) !== 0x22) fail('expected string', path);
    const start = index;
    index += 1;
    let hasEscape = false;
    while (index < length) {
      const code = text.charCodeAt(index);
      if (code === 0x22) {
        index += 1;
        const raw = text.slice(start, index);
        if (!hasEscape) return raw.slice(1, -1);
        try {
          return JSON.parse(raw);
        } catch (error) {
          fail(`invalid string escape (${error.message})`, path);
        }
      }
      if (code === 0x5c) {
        hasEscape = true;
        index += 1;
        if (index >= length) fail('unterminated string escape', path);
        const esc = text.charCodeAt(index);
        if (esc === 0x75) {
          if (index + 4 >= length) fail('unterminated unicode escape', path);
          index += 5;
        } else {
          index += 1;
        }
        continue;
      }
      if (code < 0x20) {
        fail('unescaped control character in string', path);
      }
      index += 1;
    }
    fail('unterminated string', path);
  }

  function parseNumber(path) {
    const start = index;
    if (text.charCodeAt(index) === 0x2d) index += 1;
    if (index >= length) fail('unexpected end of number', path);
    if (text.charCodeAt(index) === 0x30) {
      index += 1;
    } else if (text.charCodeAt(index) >= 0x31 && text.charCodeAt(index) <= 0x39) {
      while (index < length && text.charCodeAt(index) >= 0x30 && text.charCodeAt(index) <= 0x39) {
        index += 1;
      }
    } else {
      fail('invalid number', path);
    }
    if (index < length && text.charCodeAt(index) === 0x2e) {
      index += 1;
      const fracStart = index;
      while (index < length && text.charCodeAt(index) >= 0x30 && text.charCodeAt(index) <= 0x39) {
        index += 1;
      }
      if (index === fracStart) fail('invalid fractional number', path);
    }
    if (index < length && (text.charCodeAt(index) === 0x65 || text.charCodeAt(index) === 0x45)) {
      index += 1;
      if (index < length && (text.charCodeAt(index) === 0x2b || text.charCodeAt(index) === 0x2d)) {
        index += 1;
      }
      const expStart = index;
      while (index < length && text.charCodeAt(index) >= 0x30 && text.charCodeAt(index) <= 0x39) {
        index += 1;
      }
      if (index === expStart) fail('invalid exponent in number', path);
    }
    const raw = text.slice(start, index);
    const value = Number(raw);
    if (!Number.isFinite(value)) {
      fail(`non-finite number ${raw}`, path);
    }
    return value;
  }

  function parseValue(path, depth) {
    if (depth > maxDepth) fail(`maximum JSON depth ${maxDepth} exceeded`, path);
    skipWs();
    if (index >= length) fail('unexpected end of JSON', path);
    const code = text.charCodeAt(index);
    if (code === 0x7b) {
      index += 1;
      skipWs();
      const obj = Object.create(null);
      if (index < length && text.charCodeAt(index) === 0x7d) {
        index += 1;
        return { ...obj };
      }
      while (true) {
        skipWs();
        if (index >= length || text.charCodeAt(index) !== 0x22) {
          fail('expected object key string', path);
        }
        const key = parseString(path);
        if (Object.prototype.hasOwnProperty.call(obj, key)) {
          fail(`duplicate object key "${key}"`, path);
        }
        skipWs();
        if (index >= length || text.charCodeAt(index) !== 0x3a) {
          fail(`expected ":" after key "${key}"`, path);
        }
        index += 1;
        obj[key] = parseValue(`${path}.${key}`, depth + 1);
        skipWs();
        if (index >= length) fail('unterminated object', path);
        const sep = text.charCodeAt(index);
        if (sep === 0x7d) {
          index += 1;
          return { ...obj };
        }
        if (sep !== 0x2c) fail('expected "," or "}" in object', path);
        index += 1;
      }
    }
    if (code === 0x5b) {
      index += 1;
      skipWs();
      const arr = [];
      if (index < length && text.charCodeAt(index) === 0x5d) {
        index += 1;
        return arr;
      }
      let itemIndex = 0;
      while (true) {
        arr.push(parseValue(`${path}[${itemIndex}]`, depth + 1));
        itemIndex += 1;
        skipWs();
        if (index >= length) fail('unterminated array', path);
        const sep = text.charCodeAt(index);
        if (sep === 0x5d) {
          index += 1;
          return arr;
        }
        if (sep !== 0x2c) fail('expected "," or "]" in array', path);
        index += 1;
      }
    }
    if (code === 0x22) return parseString(path);
    if (code === 0x2d || (code >= 0x30 && code <= 0x39)) return parseNumber(path);
    if (text.startsWith('true', index)) {
      index += 4;
      return true;
    }
    if (text.startsWith('false', index)) {
      index += 5;
      return false;
    }
    if (text.startsWith('null', index)) {
      index += 4;
      return null;
    }
    fail(`unexpected token "${text.slice(index, index + 12)}"`, path);
  }

  const parsed = parseValue('$', 0);
  skipWs();
  if (index !== length) {
    fail('trailing characters after JSON value');
  }
  return parsed;
}

export function sortKeysDeep(value) {
  if (Array.isArray(value)) {
    return value.map(sortKeysDeep);
  }
  if (value !== null && typeof value === 'object') {
    const out = {};
    for (const key of Object.keys(value).sort(ordinalCompare)) {
      if (value[key] !== undefined) {
        out[key] = sortKeysDeep(value[key]);
      }
    }
    return out;
  }
  return value;
}

export function canonicalJson(value, { pretty = false } = {}) {
  const sorted = sortKeysDeep(value);
  return `${JSON.stringify(sorted, null, pretty ? 2 : 0)}\n`;
}

export function assertSafePositiveInt(value, label) {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 1) {
    throw new Error(`${label}: expected safe positive integer, got ${JSON.stringify(value)}`);
  }
  return value;
}

export function assertSafeNonNegativeInt(value, label) {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0) {
    throw new Error(`${label}: expected safe non-negative integer, got ${JSON.stringify(value)}`);
  }
  return value;
}

const UNSAFE_PATH_PATTERNS = [
  /^\/(?:Users|home|var|tmp|private|etc|opt|Volumes)\//i,
  /^[A-Za-z]:[\\/]/,
  /^\\\\/,
  /(?:^|\/)\.\.(?:\/|$)/,
  /[\u0000-\u001f\u007f]/,
];

export function normalizeSafeRelativePath(value, label = 'path', { allowNull = false } = {}) {
  if (value == null) {
    if (allowNull) return null;
    throw new Error(`${label}: required relative path is missing.`);
  }
  if (typeof value !== 'string' || value.trim().length === 0) {
    throw new Error(`${label}: path must be a non-empty string.`);
  }
  const normalized = value.replace(/\\/g, '/').replace(/^\.\//, '');
  if (normalized.startsWith('/')) {
    throw new Error(`${label}: absolute path refused for privacy/portability.`);
  }
  for (const pattern of UNSAFE_PATH_PATTERNS) {
    if (pattern.test(normalized) || pattern.test(value)) {
      throw new Error(`${label}: unsafe or machine-local path refused.`);
    }
  }
  return normalized;
}

const DISALLOWED_PRIVACY_PATTERNS = [
  /\/Users\/[^\s"'`]+/i,
  /\/home\/[^\s"'`]+/i,
  /[A-Za-z]:\\[^\s"'`]+/,
];

export function splitTopLevel(text, delimiter = '.') {
  const parts = [];
  let depthAngle = 0;
  let depthParen = 0;
  let current = '';
  for (let i = 0; i < text.length; i += 1) {
    const ch = text[i];
    if (ch === '<') depthAngle += 1;
    else if (ch === '>') depthAngle = Math.max(0, depthAngle - 1);
    else if (ch === '(') depthParen += 1;
    else if (ch === ')') depthParen = Math.max(0, depthParen - 1);
    if (ch === delimiter && depthAngle === 0 && depthParen === 0) {
      parts.push(current);
      current = '';
    } else {
      current += ch;
    }
  }
  parts.push(current);
  return parts;
}

export function normalizePortableHtmlPath(value, label = 'portableOutput') {
  const safe = normalizeSafeRelativePath(value, label, { allowNull: false });
  if (!/\.html$/i.test(safe)) {
    throw new Error(`${label}: portable Archify output must end in .html (got "${safe}").`);
  }
  return safe;
}

export function assertNoMachineLocalLeaks(serializedText, label = 'output') {
  for (const pattern of DISALLOWED_PRIVACY_PATTERNS) {
    const match = serializedText.match(pattern);
    if (match) {
      throw new Error(`${label}: refused potential machine-local path leak (${match[0].slice(0, 24)}...).`);
    }
  }
}
