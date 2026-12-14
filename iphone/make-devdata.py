#!/usr/bin/env python3
"""シミュレータで再生を確かめるためのデータを devdata/ に作る (git の対象外)。

Bandcamp には一切つながない。音は ffmpeg で作った短い音で、作品ページの宛先は
実在しない .invalid。音声の URL は期限内のキャッシュとして置くので、リクエストは出ない。
"""
import datetime
import hashlib
import json
import pathlib
import shutil
import subprocess

PORT = 8765
SECONDS = 20
PAGE = "https://benrify-test.invalid/album/tones"
BROKEN_PAGE = "https://benrify-test.invalid/album/broken"

root = pathlib.Path(__file__).resolve().parent / "devdata"
shutil.rmtree(root, ignore_errors=True)
audio = root / "audio"
audio.mkdir(parents=True)

now = datetime.datetime.now(datetime.timezone.utc)
expires = int((now + datetime.timedelta(days=2)).timestamp())


def track(number, title, page, stream):
    return {"TrackId": number, "Title": title, "Artist": "テスト音源", "AlbumTitle": "Tones", "TrackUrl": page,
            "SourcePageUrl": page, "DurationSeconds": SECONDS, "StreamUrl": stream}


good = []
for i, hz in enumerate([262, 294, 330, 349, 392], start=1):
    subprocess.run(["ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", f"sine=frequency={hz}:duration={SECONDS}",
                    "-af", "volume=0.1", "-b:a", "128k", str(audio / f"{i}.mp3")], check=True)
    good.append(track(i, f"音 {i} ({hz} Hz)", PAGE, f"http://localhost:{PORT}/{i}.mp3?ts={expires}"))

# ページは期限内だが、音声のファイルが無い曲 (再生の失敗の確認用)
missing = track(90, "音声が無い曲", PAGE, f"http://localhost:{PORT}/missing.mp3?ts={expires}")
# ページが取れない曲 (キャッシュに無い)
broken = track(91, "ページが取れない曲", BROKEN_PAGE, None)

page = {"Type": 0, "Id": 1, "Title": "Tones", "Artist": "テスト音源", "Url": PAGE,
        "Tracks": good + [missing], "FetchedAt": now.isoformat()}
digest = hashlib.sha1(PAGE.encode()).hexdigest()
cached = root / "cache" / "tralbum-v2" / digest[:2] / f"{digest}.json"
cached.parent.mkdir(parents=True)
cached.write_text(json.dumps({"Key": PAGE, "SavedAt": now.isoformat(), "Value": page}))


def queued(t):
    return {**t, "StreamUrl": None}


queues = [
    {"Id": "normal", "Name": "普通の 5 曲", "Tracks": [queued(t) for t in good]},
    {"Id": "faulty", "Name": "失敗まじり", "Tracks": [queued(t) for t in (good[0], missing, broken, good[1])]},
]
(root / "queues.json").write_text(json.dumps({"Version": 1, "SelectedId": "normal", "Queues": queues}, ensure_ascii=False))

# 同期の相手 (FakePc) のデータ。iPhone 側の曲と同じ音を使う
pc = root / "pc"
pc.mkdir()
pc_queues = [
    {"Id": "normal", "Name": "普通の 5 曲", "Tracks": [queued(t) for t in good]},
    {"Id": "later", "Name": "あとで聴く", "Tracks": [queued(good[4])]},
    {"Id": "empty", "Name": "空のキュー", "Tracks": []},
]
(pc / "queues.json").write_text(json.dumps({"Version": 1, "SelectedId": "normal", "Queues": pc_queues}, ensure_ascii=False))
checked = [{"TrackId": 2, "Title": good[1]["Title"], "Artist": "テスト音源", "AlbumTitle": "Tones", "TrackUrl": PAGE, "CheckedAt": now.isoformat()}]
(pc / "checked.json").write_text(json.dumps(checked, ensure_ascii=False))

print(f"{root} に作りました。音声は: python3 -m http.server {PORT} --bind 127.0.0.1 --directory {audio}")
