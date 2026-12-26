# SMFMF: data format, storage in music files, application behaviour

Evidence labels: **[G]** observed in output of the original analyser (golden files); **[C]** read in the machine code / shipped JavaScript, not executed; **[I]** inferred.
What was run: the parser `tone_fmt/smfmf.py` decodes every block to fields and re-encodes it. All 240 golden files (80 signals x 3 parameter sets) round-trip byte for byte. **No tag writer was executed**: section 3 is static analysis only, so tag bytes have no golden files.

No encryption, signature or checksum exists in the data or in any of the storage paths below [C, G]. No coefficient table is needed for anything in this document.

Source analyser: MMLib11.dll, SHA-256 `0629f59999dea2e9199354f0361bb8e170b165fdbca434796f303aff6b6ca27a`, image base 0x10000000. Addresses are virtual addresses.

## 1. Container

There is no file header. The data is a plain concatenation of blocks. **All integers and floats are big-endian.**

| offset | type | value |
|---|---|---|
| +0 | char[4] | block id |
| +4 | char[4] | owner, `STAE` |
| +8 | char[4] | sub owner, `MMLW` |
| +12 | u8 | 1 |
| +13 | u8 | 0 |
| +14 | u16 | version, 0x8000 |
| +16 | u32 | payload size, header excluded |
| +20 | bytes | payload |

Reader (0x10023340) [C]: loop while at least 20 bytes remain. If a size runs past the end the whole parse fails (0 blocks). Fewer than 20 trailing bytes are ignored.

### 1.1 Order and presence

Write order (0x10022be0): `GBPM, GVNM*, STBF, STSA, STNM*, STMO, STHF, STMM, VNDM*`.

- `GVNM` and `STNM` appear only if analyser parameter 4 is VARIANT_TRUE.
- `VNDM` appears only with undocumented parameter 0xF8E0004.
- **Music Center's output has neither [C, G].** mediacore (0x107eb320) sets parameter 4 to VT_BOOL with the value **1**, but MMLib (0x1000921a) tests `word == -1`, so the option stays off. Reproduce the app: do not write GVNM/STNM/VNDM.
- Enough-data gate: `frameCounter + 0x128 >= 0xEDA`. If it fails, `GBPM`, `STMO`, `STHF` are omitted and `STBF` is 36 x 0xFF. `STSA` and `STMM` are still written.
- `STSA` is omitted if there are no entries, `STMM` if there are no beat records [C].

Goldens for the app's settings: 55 signals give `GBPM STBF STSA STMO STHF STMM`; 25 (short, silent or impulse signals, e.g. 20/30/32 s) give `STBF STSA STMM`. The 33 s signal passes the gate, the 32 s one does not. `silence_60s` also fails it, probably because leading silence is skipped before counting [I].

### 1.2 Quantisation

`byte(x) = clamp(int(x), 0, 254)`; 255 means unknown. Float to int truncates toward zero.

### 1.3 GBPM (4)
f32 bpm (from double, minimum 0).

### 1.4 STBF (36)
Byte i = result id i (0..35), quantised as above. Byte 1 = bpm, truncated. **Byte 28 is always 0xFF.** Meanings of the other bytes belong to the algorithm specification. Source offsets in the analyser's result object:

| byte | source | byte | source | byte | source |
|---|---|---|---|---|---|
| 0 | +0x154 (float) | 11..20 | +0xC8, +4 each | 27 | +0x9C |
| 1 | bpm | 21 | +0x1C0 | 28 | 0xFF |
| 2, 3 | +0x2F4, +0x2F8 | 22 | +0x2E8 | 29..33 | +0x1C8, +4 each |
| 4 | +0xAC | 23, 24 | +0x1DC, +0x1C4 | 34 | +0xA4 |
| 5..10 | +0xB0, +4 each | 25, 26 | +0xA0, +0x2F0 | 35 | +0xA8 |

### 1.5 STSA (4 x (1+n))
i32 milliseconds. First the chosen highlight/chorus start, then the candidate list, stored in reverse of the analyser's order. To each value add `trunc(leadingSilenceSamples / (rate*0.001))`, then clamp to 0..0x7FFFFFFF. Example (pop_c_120): 55, 55, 4055.

### 1.6 STMO (160)
For id 0x0100..0x0109, for quarter 0..3: `{u16 id, u8 quarter, u8 value}`. The same value is written in all four quarters. Values are internal results 0x41..0x4A in order.

### 1.7 STHF (160)
40 records `{u16 id, u8 value, u8 0}`, ids 0x0800..0x0827 ascending. An entry whose computation returns an error is left out [C]. Record 0x0800+i holds internal result 0x19+i, plain ascending. [corrected: an earlier version listed a permutation, which matches no golden file]

### 1.8 GVNM (8), STNM (6): not written by the app
GVNM: f32 peak (largest positive int16 sample, as float), f32 loudness = sum over channels of `sqrt(sumsq/n)*32767`.
STNM: f32 loudness, i16 peak.

### 1.9 VNDM (277): not written by the app
`"application/timeraws\0"` (21 bytes) + 64 f32 (debug integers converted to float).

### 1.10 STMM (beats, chords, key, structure)

**A. Segment table.** u32 `size = n*58+2`; u16 n; n records of 58 bytes:

| off | type | meaning |
|---|---|---|
| 0 | u16 | segment index |
| 2 | u32 | byte offset of first event |
| 6 | u32 | byte offset of last event = (events so far - 1)*10 |
| 10 | 4 x u32 | 0xFFFFFFFF |
| 26 | f32 | bpm |
| 30 | u8, u8 | 4, 4 (time signature [I]; constant in all goldens) |
| 32 | u16 | measure count |
| 34 | u16 | key: 0x7F none, else `(key+1) \| 0x80`, key 0..11 |
| 36 | 22 bytes | 0 |

A new segment begins at each key change. The measure counter starts at **1** for the first segment, is incremented at every beat that opens a new measure (including the very first), and is reset to 1 when a segment closes. The first segment is therefore one higher than the real count (29 bars give 30). Keep this.

**B. Body.**

| type | value |
|---|---|
| u32 | total = 0x24 + 4*nt + 10*ne (this field excluded) |
| u32 | header length = 0x1C + 4*nt |
| u32 | sample rate |
| u32 | time of last event |
| u32 | 0 |
| u32 | time of last event - 1 (0 if that time is 0) |
| u8, u8 | channels, bits per sample |
| u16 | nt = number of distinct top bytes among event codes |
| u32 | 0xFFFFFFFF |
| u32 | ne = number of events |
| nt x u32 | `topByte<<24 \| count`, ascending |
| u32 | ne*10 |
| ne x 10 | u16 `bar<<4 \| (beat & 15)`, u32 code, u32 time |

`time = trunc(rate*0.001*beat_ms) + leadingSilenceSamples` (samples). Leading silence = initial frames whose samples are all zero. `bar = measure - firstMeasure + 1`.

**C. Codes.** nm = 1 on the first beat of a measure.

| event | code |
|---|---|
| meta | `(0x5E \| nm)<<23 \| value<<7 \| kind` |
| beat | `0x010000FF \| nm<<21` |
| chord | `0x09000000 \| q<<5 \| deg<<2 \| acc` |
| part | `0x10000000 \| nm<<23 \| kind<<7` |

Meta kinds: 1 segment start (value = segment index; 0xFFFF at the end), 2 key (`(key+1) & 0x3F`), 3 tempo (int bpm), 4 value 0 (time signature [I]), 0x10 start of data, 0x11 end of data.

Chord: q = 0x24 major (`chord/12 == 0`), 0x22 minor (`== 1`). (deg,acc) by `(chord%12 - key) mod 12`:
0:(1,0) 1:(1,2) 2:(2,0) 3:(3,1) 4:(3,0) 5:(4,0) 6:(4,2) 7:(5,0) 8:(5,2) 9:(6,0) 10:(7,1) 11:(7,0). With no valid key the code is 0x0900001F.

Part kinds: 1 intro; 2..7 section labels 0..5; 8 chorus; 0x0A non-melodic (label -1); 0x1F ending.

**D. Emission order.**
1. At the first beat: segment start (index 0), start of data, key, tempo, meta 4, first part (if its time <= the beat's), chord.
2. For each beat: if the key changed: meta 1 (index+1), close the segment, meta 2 (that meta 1 is the last event of the closed segment and also the first of the new one). If the chord **root** (`chord % 12`) changed: chord. Then the beat. Then a part if its time equals the beat's time. Advance the part pointer when its time <= the beat's.
3. At the end, with the last beat's position and nm: meta 0x11, then meta 1 with value 0xFFFF, and close the last segment.

Quirks to keep: a major/minor change on the same root emits no chord; a key change does not repeat the chord.

**E. Part list** (0x10026490) from section changes in the beat records: chorus if the label equals the chorus label or the start index equals the chorus start; label -1 is kind 1 at the start, 0x1F if last, else 0x0A; index 0 becomes kind 1 at time 0; labels 0..5 become label+2; others are dropped.

## 2. Update and merge rules

**IsSmfmfUpdatable** (0x100097e0) [C]. "Updatable" means analyse again.
- Null: E_POINTER. Unparsable or empty: S_OK (updatable).
- Required blocks: GBPM, STBF, STSA, STMO, STHF, STMM (+ GVNM, STNM with parameter 4 on). Owner must be STAE, except that STBF is matched by id alone.
- A required block with version < 0x8000: S_OK.
- STBF of size 36, all 0xFF: S_FALSE (track too short; do not retry).
- Any required block missing: S_OK. All present: S_FALSE.

**MergeSmfmf(a, b)** (0x10009cc0) [C]. Start with a's blocks. For each block of b find the first block of a with the same id. None: append. Same owner (or id STBF): keep the higher version, a on a tie. Different owner: append. E_FAIL if either side parses to 0 blocks.

**What Music Center does** [C]: it does not call MergeSmfmf.
1. Read the file's existing data. If present and not updatable, reuse those bytes and skip analysis.
2. Otherwise analyse. If old data existed, output all new blocks, then each old block whose key `id + owner + version(%04X)` is not among the new ones. This keeps foreign blocks such as `ELYR` (lyrics).
3. `hasTwelveTone` = the data contains an STBF block.

## 3. Storage in music files

The tag engine calls the property **0x1707**.

| container | storage | device engine flag |
|---|---|---|
| MP3 | ID3v2 GEOB | 1 |
| MP4/M4A/3GP | ID3v2 tag in `moov/meta/ID32`, GEOB | 1 |
| FLAC | APPLICATION block, id `SMFM` | 1 |
| WMA | ASF Metadata Library, `SMFMF` | 1 |
| OMA/AA3 | ea3 tag, GEOB | 1 |
| AIFF/AIFC | `ID3 ` chunk, GEOB | 0 |
| DSF | ID3v2 tag, GEOB | 0 |
| **WAV** | **none**: put returns 0x80040A05 | 0 |
| **APE** | **none**: property id and name absent from OpcApe.dll [I] | 0 |
| DFF | no write path found (unknown) | 0 |

"Device engine flag" is the table in Msc.dll (0x6357cc80, `IsContainableSMFMF`): lower-cased extension, unknown = 0. Also 1: .wmv .m4v .fla .mgv .mpg .mpeg.

### 3.1 GEOB body (all ID3-based containers) [C]
```
00                          text encoding ISO-8859-1
"application/SMFMF" 00      MIME, lower-case a
00                          empty file name
"USR_SMFMF" 00              description
<SMFMF bytes>
```
Frame id `GEOB` (v2.3/v2.4), `GEO` (v2.2). Frame flags 0. Frame size: v2.2 24-bit, v2.3 plain big-endian, v2.4 syncsafe.

- An existing tag keeps its version. A new tag is `ID3 03 00`, flags 0, 0xFF6 bytes of padding.
- Finding: compare the **description** with `USR_SMFMF`; accept encodings 0 to 3. The MIME is not checked.
- Writing: all GEO/GEOB frames are deleted, then the ones the library knows are rewritten (property 0x2100 first). A GEOB unknown to it is therefore probably lost [I]; a port should preserve such frames.
- Some DLLs also hold prefix templates spelt `Application/SMFMF` (encodings 0, 1 LE/BE, 2). They serve to recognise and strip a GEOB prefix. Compare MIME without case when reading.

### 3.2 MP4/M4A
Path `moov/meta`:
```
u32 size 'meta' u32 0
  u32 0x21 'hdlr' u32 0, u32 0, 'ID32', 12 x 00, 00
  u32 (14+tagLength) 'ID32' u32 0, u16 0x15C7 ("eng"), <complete ID3v2 tag>
```
The tag is made by the same library in memory, so it is ID3v2.3 with the GEOB of 3.1. This is separate from iTunes `udta/meta/ilst`; nothing is stored there.

### 3.3 FLAC
Metadata block type 2 (APPLICATION), id bytes `53 4D 46 4D` ("SMFM", four letters), then the SMFMF bytes with no prefix. Reader: first such block with length >= 4. Writer: replace that block in place; if there is none, append after the last block, or insert before the last block if that is PADDING.

### 3.4 WMA
In the ASF Header Extension Object, Metadata Library Object (GUID 44231C94-9498-49D1-A141-1D134E457054), little-endian record:
```
u16 0 language index, u16 0 stream, u16 0x000C name length, u16 1 type (byte array),
u32 data length, "SMFMF\0" UTF-16LE, <SMFMF bytes>
```
The writer first removes the attribute through the Windows Media API, then rewrites the header into `<file>.tmp` and renames it over the original. It updates the sizes of the library, header extension and header objects and the library record count, and creates the library object if missing.

### 3.5 OMA/AA3
Tag `65 61 33 03 00 00` + u32 size (syncsafe [I]). Frames have a 10-byte header: id, u32 plain big-endian size, u16 flags. Frame `GEOB` with the body of 3.1 (encoding 0). The flags come from a caller field whose value was not traced; 0 is expected [I].

### 3.6 AIFF/AIFC
(Port note: TagLibSharp appends an ID3 chunk without adding it to the FORM size. Accept a tag there and correct the size when writing.)
Only when the file starts with `FORM` and the type is `AIFF` or `AIFC`. Chunk id `ID3 ` (upper case, trailing space), big-endian size, containing the ID3v2 tag. If missing it is appended at the end; the chunk and FORM sizes are updated.

### 3.7 DSF
The ID3v2 tag at the DSF metadata pointer, GEOB as in 3.1 (DSDProcessUnit.dll has its own copy of the ID3 library).

## 4. PC file, side file, device

[C, from the JavaScript]
1. The analysis result is set as property `smfmf` on **the PC audio file itself** (every rendition).
2. If the file did not accept it (WAV, APE, ...), the bytes go to `<fringe folder of the audio id>/smfmf.bin`, and the database record's `smfmf` holds that path. With no data an empty file is written.
3. Reading takes the side file first, then the file's property.
4. For transfer and export, `smfmf` is one of the properties given to the device engine with the track.
5. Backup and restore copy the side file under the name `smfmf.bin}` (sic). Import from an older application copies its SMFMF file to the side file.

[C, Msc.dll] When the extension's flag is 1 and an engine option is on, the exporter uses a copy step that opens the **device copy**, reads 0x1707, filters it and writes it back. The filter keeps only `GBPM GVNM STBF STSA STMO STHF STNM STMM`, i.e. it removes `ELYR` and anything else. The option is a device capability, `DeleteExcept12toneFromSmfmf`. Built-in entries naming the application "Twelvetone":

| device entry | filter |
|---|---|
| NW-S630F/S730F, NW-X1000, NWD-W202 | true |
| unit-test entry FFFF | false |

The other seven entries in that list (A800, S610F, S710F, A910, A820, S640/S740, A840) do not name it. The list contains only old models; how current Walkmans are described was not found.

Consequence: for WAV and APE the original has no in-file storage, so no analysis reaches the device inside the file. No other device-side delivery was found (unknown, not proven absent).

## 5. What the PC application shows and does [C]

State is `analysis.twelveTone` in the track record: **1** analysed; **-1** analysis impossible (engine result -6210 or -6209, the PCM-length errors [I]); **0 or absent** not analysed. `has12toneInfo` = value present and not 0, **so -1 also shows as analysed**.

- 1 is set when `smfmf` is saved, or at import when the file has an STBF block. Migration maps 0, 1, 2 to 0, 1, -1.
- List column and property dialog row "12 TONE ANALYSIS": "Analyzed" / "Not analyzed". Column default width 60. No mood, chord or bpm is displayed on the PC.
- Settings, automatic retrieval, three check boxes: song information (1), jacket photo (2), 12 TONE ANALYSIS (4). Default all three. They are disabled when automatic retrieval is off; choosing none with it on is an error (`msg-setting-error-no-auto-retrive-property`).
- Background run: a track qualifies if bit 4 is set and `has12toneInfo` is false. The user can also start it from the track context menu.
- Saving always overwrites `smfmf`, even in fill-gaps mode.
- Progress events: 101 general, 201 music id, 301 12-tone, 102 end.
- CD import stores the analysis after ripping.

## 6. Known gaps
- No tag writer was executed; verify written files by reading them back with the original, or on a Walkman.
- Whether current Walkman models need or use blocks beyond those listed; how they receive data for WAV/APE.
- OMA frame flags; DFF writing.
- Meaning of the constants marked [I] in STMM (4/4, meta kind 4).
- CD import failure sets the edit property `smfmfInvalid`, while saving looks at `smfmfState`; so -1 is probably not recorded in that case.
