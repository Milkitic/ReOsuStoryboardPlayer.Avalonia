import test from 'node:test';
import assert from 'node:assert/strict';
import {abort, addFrame, copyData} from '../ReOsuStoryboardPlayer.Avalonia.Browser/wwwroot/videoExport.js';

test('browser export samples fractional frame intervals, trims mono audio and pads its end', async t => {
    const oldFrame = globalThis.VideoFrame;
    const oldAudio = globalThis.AudioBuffer;
    t.after(() => {
        globalThis.VideoFrame = oldFrame;
        globalThis.AudioBuffer = oldAudio;
    });
    globalThis.VideoFrame = class {
        constructor(data, options) { this.data = data; Object.assign(this, options); }
    };
    globalThis.AudioBuffer = class {
        constructor({length}) { this.planes = [new Float32Array(length), new Float32Array(length)]; }
        getChannelData(i) { return this.planes[i]; }
    };

    const samples = Float32Array.from({length: 48000}, (_, i) => i);
    const blocks = [];
    let end = 0, closed = 0;
    const job = {
        width: 2, height: 2, fps: 59, startMs: 100, audioLength: 48000, audioPosition: 0,
        decoded: {numberOfChannels: 1, getChannelData(i) { assert.equal(i, 0); return samples; }},
        audio: {add(block) { blocks.push(block); }},
        media: {VideoSample: class {
            constructor(frame) { this.frame = frame; }
            close() { closed++; }
        }},
        video: {async add({frame}) {
            assert.equal(frame.timestamp, end);
            assert.equal(frame.data[0], 17);
            end += frame.duration;
        }}
    };

    for (let index = 0; index < job.fps; index++) {
        const rgba = new Uint8Array(16).fill(17);
        copyData(job, rgba);
        rgba.fill(0); // Simulate reuse of the borrowed Skia memory.
        await addFrame(job, index);
    }
    assert.equal(end, 1000000);
    assert.equal(closed, job.fps);
    assert.equal(job.audioPosition, 48000);
    for (const {planes} of blocks) assert.deepEqual(planes[0], planes[1]);
    const pcm = blocks.flatMap(block => Array.from(block.planes[0]));
    assert.equal(pcm[0], 4800);
    assert.equal(pcm[43199], 47999);
    assert.ok(pcm.slice(43200).every(x => x === 0));
});

test('cancellation aborts the file transaction even after a muxer failure', async () => {
    const calls = [];
    await abort({
        output: {async cancel() { calls.push('cancel'); throw new Error('already closed'); }},
        writer: {async abort() { calls.push('abort'); }},
        removeTemp() { calls.push('remove'); }
    });
    assert.deepEqual(calls, ['cancel', 'abort', 'remove']);
});
