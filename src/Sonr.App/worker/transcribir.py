import argparse
import json
import wave
import numpy as np

parser = argparse.ArgumentParser()
parser.add_argument("--audio", required=True)
parser.add_argument("--model", required=True)
parser.add_argument("--language", default="es")
parser.add_argument("--threads", type=int, default=4)
parser.add_argument("--start-chunk", type=int, default=0)
args = parser.parse_args()

from faster_whisper import WhisperModel

model = WhisperModel(args.model, device="cpu", compute_type="int8", cpu_threads=max(1, args.threads), local_files_only=True)
chunk_seconds = 300

with wave.open(args.audio, "rb") as source:
    rate = source.getframerate()
    channels = source.getnchannels()
    width = source.getsampwidth()
    frames_per_chunk = rate * chunk_seconds
    total_frames = source.getnframes()
    chunks = (total_frames + frames_per_chunk - 1) // frames_per_chunk
    for chunk in range(args.start_chunk, chunks):
        start_seconds = chunk * chunk_seconds
        print(json.dumps({"type": "progress", "audio_seconds": start_seconds}), flush=True)
        source.setpos(chunk * frames_per_chunk)
        frames = source.readframes(frames_per_chunk)
        if not frames:
            continue
        if width != 2:
            raise RuntimeError("El WAV normalizado debe usar PCM de 16 bits.")
        samples = np.frombuffer(frames, dtype=np.int16).astype(np.float32) / 32768.0
        if channels > 1:
            samples = samples.reshape(-1, channels).mean(axis=1)
        # FFmpeg entrega PCM mono a 16 kHz. La matriz evita decodificadores externos
        # y conserva el funcionamiento cuando cambia la versión de PyAV.
        segments, info = model.transcribe(
            samples,
            language=None if args.language in ("", "auto") else args.language,
            vad_filter=True,
            vad_parameters={"min_silence_duration_ms": 500},
            beam_size=3,
            condition_on_previous_text=False,
        )
        for segment in segments:
            text = segment.text.strip()
            if not text:
                continue
            probability = max(0.0, min(1.0, 2.718281828 ** segment.avg_logprob))
            print(json.dumps({
                "type": "segment",
                "start": start_seconds + segment.start,
                "end": start_seconds + segment.end,
                "text": text,
                "probability": probability,
            }, ensure_ascii=False), flush=True)
        print(json.dumps({"type": "chunk_done", "next_chunk": chunk + 1}), flush=True)
print(json.dumps({"type": "done"}), flush=True)
