const sampleRate = 48000;

export async function create(name, width, height, fps, bitrate, startMs, endMs, hevc, hardwareAcceleration) {
    if (!globalThis.VideoEncoder || !globalThis.VideoFrame)
        throw new Error('MP4 export needs a browser with WebCodecs on HTTPS or localhost.');
    if (!name.toLowerCase().endsWith('.mp4') || /[<>:"/\\|?*]/.test(name))
        throw new Error('Enter a file name ending in .mp4 without a folder path.');

    // Keep the user's activation for the picker. Defer loading the muxer until export.
    let file;
    if (globalThis.showSaveFilePicker) {
        try {
            file = await globalThis.showSaveFilePicker({
                suggestedName: name,
                types: [{ description: 'MP4 video', accept: { 'video/mp4': ['.mp4'] } }]
            });
        } catch (error) {
            if (error.name === 'AbortError') return null;
            if (error.name !== 'SecurityError') throw error; // Embedded pages may only download.
        }
    }

    const media = await import('./vendor/mediabunny.js');
    const codec = hevc ? 'hevc' : 'avc';
    const encoding = { quality: new media.Quality({ bitrate }), hardwareAcceleration };
    if (!await media.canEncodeVideo(codec, { ...encoding, width, height, frameRate: fps }))
        throw new Error('This browser cannot encode the selected video settings. Try automatic H.264 at 720p.');
    const video = new media.VideoSampleSource({ codec, ...encoding });
    return { media, name, file, width, height, fps, startMs, endMs, video };
}

// .NET borrows the view from Skia or a managed stream. Do not retain it across an await.
export function copyData(job, view) {
    job.data = view.slice();
}

export async function addAudio(job) {
    const { media } = job;
    const settings = { sampleRate, numberOfChannels: 2, quality: new media.Quality({ bitrate: 192000 }) };
    const codec = await media.canEncodeAudio('aac', settings) ? 'aac' : 'opus';
    if (codec === 'opus' && !await media.canEncodeAudio(codec, settings))
        throw new Error('This browser cannot encode AAC or Opus. Disable audio to export video only.');

    const decoder = new OfflineAudioContext(2, 1, sampleRate);
    job.decoded = await decoder.decodeAudioData(job.data.buffer);
    job.data = null;
    job.audio = new media.AudioBufferSource({ codec, quality: settings.quality });
    job.audioPosition = 0;
    job.audioLength = (job.endMs - job.startMs) * sampleRate / 1000;
}

async function makeTarget(job) {
    const { media } = job;
    // Without a native picker, spool the download to temporary browser storage if possible.
    if (!job.file && navigator.storage?.getDirectory) {
        try {
            const folder = await navigator.storage.getDirectory();
            const key = crypto.randomUUID() + '.mp4';
            job.file = await folder.getFileHandle(key, { create: true });
            job.removeTemp = () => folder.removeEntry(key).catch(() => {});
        } catch {
            // Private browsing can disable storage.
        }
    }
    if (!job.file) return new media.BufferTarget();

    // Only commit the file after writing the MP4 trailer. Cancelling a muxer may close its stream.
    job.writer = await job.file.createWritable();
    const stream = new WritableStream({ write: chunk => job.writer.write(chunk) });
    return new media.StreamTarget(stream, { chunked: true, chunkSize: 1024 * 1024 });
}

export async function start(job) {
    const { media } = job;
    job.target = await makeTarget(job);
    job.output = new media.Output({ format: new media.Mp4OutputFormat({ fastStart: false }), target: job.target });
    job.output.addVideoTrack(job.video, { frameRate: job.fps });
    if (job.audio) job.output.addAudioTrack(job.audio);
    await job.output.start();
}

async function writeAudio(job, end) {
    // Clip the original track in sample units. Unfilled samples stay silent past the song's end.
    const length = end - job.audioPosition;
    if (!length) return;
    const block = new AudioBuffer({ length, sampleRate, numberOfChannels: 2 });
    const first = job.startMs * sampleRate / 1000 + job.audioPosition;
    for (let channel = 0; channel < 2; channel++) {
        const samples = job.decoded.getChannelData(Math.min(channel, job.decoded.numberOfChannels - 1));
        block.getChannelData(channel).set(samples.subarray(first, first + length));
    }
    await job.audio.add(block);
    job.audioPosition = end;
}

export async function addFrame(job, index) {
    const { width, height, fps, data } = job;
    const timestamp = Math.round(index * 1e6 / fps);
    const end = Math.round((index + 1) * 1e6 / fps);
    const frame = new VideoFrame(data, {
        format: 'RGBA', codedWidth: width, codedHeight: height, timestamp, duration: end - timestamp,
        transfer: [data.buffer]
    });
    job.data = null;
    const sample = new job.media.VideoSample(frame);
    try {
        // Respect encoder and file backpressure instead of queuing an entire song in RAM.
        await job.video.add(sample);
    } finally {
        sample.close();
    }

    if (job.audio) {
        const until = Math.min(job.audioLength, Math.round((index + 1) * sampleRate / fps));
        if (until - job.audioPosition >= sampleRate / 4 || until === job.audioLength)
            await writeAudio(job, until);
    }
}

export async function finish(job) {
    await job.output.finalize();
    await job.writer?.close();
    if (job.file && !job.removeTemp) return;

    const blob = job.file ? await job.file.getFile() : new Blob([job.target.buffer], { type: 'video/mp4' });
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = job.name;
    link.click();
    const remove = job.removeTemp;
    setTimeout(() => {
        URL.revokeObjectURL(link.href);
        remove?.();
    }, 60000);
}

export async function abort(job) {
    await job.output?.cancel().catch(() => {});
    await job.writer?.abort().catch(() => {});
    await job.removeTemp?.();
}
