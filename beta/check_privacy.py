"""Vérifie qu'un dossier d'application ne contient aucune information personnelle : cherche chaque terme donné
(nom d'utilisateur Windows, nom du PC, dossier du projet…) dans tous les fichiers, texte et binaires, sans tenir compte
de la casse. Les .zip et les exe .NET à fichier unique (compressés) sont décompressés en mémoire et fouillés aussi, ainsi
que les noms de fichiers. Code de sortie 1 si un terme est trouvé ou si une archive n'a pas pu être fouillée.
Usage : check_privacy.py <dossier ou fichier> <terme> [<terme>…]
"""
import io, os, re, struct, sys, zipfile, zlib

sys.stdout.reconfigure(encoding='utf-8')
if len(sys.argv) < 3: sys.exit(__doc__)
root, terms = sys.argv[1], [t for t in sys.argv[2:] if len(t) >= 3]
if not os.path.exists(root): sys.exit(f'introuvable : {root}')
if not terms: sys.exit('aucun terme de 3 caractères ou plus')
needles = [(t, t.lower().encode('utf-8')) for t in terms]
# variantes en UTF-16 (chaînes .NET dans l'exe)
needles += [(t + ' (UTF-16)', t.lower().encode('utf-16-le')) for t in terms]
# seule exception : un terme tombé par hasard dans un identifiant d'extension Chromium (32 lettres de a à p, format
# interne fixe ; cas rencontré dans msedge.dll du runtime WebView2 de Microsoft, 21/10)
EXT_ID = re.compile(rb'(?<![a-z])[a-p]{32}(?![a-z])')
# marque des exe .NET à fichier unique (bundle_marker.cpp du dépôt dotnet/runtime), précédée de la position de l'en-tête
BUNDLE = bytes.fromhex('8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae')
MAX_DEPTH = 8
found = errors = scanned = 0


def in_extension_id(data, start, end):
    left, right = max(0, start - 32), min(len(data), end + 32)
    return any(m.start() <= start and end <= m.end() for m in EXT_ID.finditer(data, left, right))


def search(name, data):
    global found
    data = data.lower()
    for label, n in needles:
        pos, real, skipped = data.find(n), 0, 0
        while pos >= 0:
            if in_extension_id(data, pos, pos + len(n)): skipped += 1
            else: real += 1
            pos = data.find(n, pos + 1)
        if real:
            found += 1
            print(f'TROUVÉ « {label} » dans {name}')
        elif skipped:
            print(f'ignoré « {label} » dans {name} : {skipped} fois dans un identifiant d\'extension Chromium')


def bundle_entries(data):
    """Fichiers d'un exe .NET à fichier unique : (chemin, position, taille, taille compressée ou 0)."""
    mark = data.find(BUNDLE)
    header = struct.unpack_from('<q', data, mark - 8)[0] if mark >= 8 else 0
    if header == 0: return []  # exe .NET ordinaire
    f = io.BytesIO(data)
    f.seek(header)

    def read(fmt): return struct.unpack(fmt, f.read(struct.calcsize(fmt)))

    def text():
        size = shift = 0
        while True:
            b = f.read(1)[0]
            size |= (b & 127) << shift
            shift += 7
            if b < 128: return f.read(size).decode('utf-8')

    major, _, count = read('<IIi')
    if major not in (2, 6): raise ValueError(f'format d\'exe .NET inconnu ({major})')
    text()  # identifiant
    read('<qqqqQ')  # deps.json, runtimeconfig.json, options
    entries = []
    for _ in range(count):
        offset, size = read('<qq')
        packed = read('<q')[0] if major >= 6 else 0
        read('<B')
        entries.append((text(), offset, size, packed))
    return entries


def scan(name, data, depth=0):
    global errors, scanned
    scanned += 1
    search(name + ' (nom du fichier)', name.rsplit('!', 1)[-1].encode('utf-8'))
    try:
        if depth > MAX_DEPTH: raise ValueError('trop d\'archives imbriquées')
        if data[:4] in (b'PK\3\4', b'PK\5\6'):
            with zipfile.ZipFile(io.BytesIO(data)) as z:
                search(name + ' (commentaires)', b'\n'.join([z.comment] + [i.comment + i.extra for i in z.infolist()]))
                for i in z.infolist(): scan(f'{name}!{i.filename}', z.read(i), depth + 1)
            return
        if data[:2] == b'MZ':
            rest = bytearray(data)
            for path, offset, size, packed in bundle_entries(data):
                part = data[offset:offset + (packed or size)]
                if packed: part = zlib.decompress(part, -15)
                if len(part) != size: raise ValueError(f'{path} : taille inattendue')
                scan(f'{name}!{path}', part, depth + 1)
                rest[offset:offset + (packed or size)] = bytes(packed or size)  # déjà fouillé
            data = bytes(rest)
        elif data[:6] == b'7z\xbc\xaf\x27\x1c' or data[:4] == b'Rar!' or data[:3] == b'\x1f\x8b\x08':
            raise ValueError('format compressé non géré')
    except Exception as e:
        errors += 1
        print(f'NON FOUILLÉ : {name} ({type(e).__name__} : {e})')
    search(name, data)


if os.path.isfile(root):
    files = [(os.path.basename(root), root)]
else:
    files = [(os.path.relpath(os.path.join(d, f), root), os.path.join(d, f)) for d, _, names in os.walk(root) for f in names]
for name, path in files:
    with open(path, 'rb') as f: data = f.read()
    scan(name, data)
print(f'Vérification des informations personnelles : {len(terms)} terme(s), {scanned} fichier(s) fouillé(s), '
      f'{found} occurrence(s), {errors} archive(s) non fouillée(s)')
sys.exit(1 if found or errors else 0)
