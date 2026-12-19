import test from 'node:test';
import assert from 'node:assert/strict';
import {close, create, elapsed, setVolume, start, stop, write} from '../ReOsuStoryboardPlayer.Avalonia.Browser/wwwroot/webAudio.js';

test('successive interleaved PCM blocks fill the right channel and offset', t => {
    const previous = globalThis.AudioBuffer;
    t.after(() => { globalThis.AudioBuffer = previous; });
    globalThis.AudioBuffer = class {
        constructor({length, numberOfChannels}) {
            this.numberOfChannels = numberOfChannels;
            this.data = Array.from({length: numberOfChannels}, () => new Float32Array(length));
        }
        getChannelData(channel) { return this.data[channel]; }
    };
    const stereo = create(2, 44100, 4);
    const copy = (output, values, offset) => write(output, new Uint8Array(new Float32Array(values).buffer), offset);
    copy(stereo, [.5, -.5, .25, -.25], 1);
    copy(stereo, [1, -1], 3);
    assert.deepEqual([...stereo.buffer.data[0]], [0, .5, .25, 1]);
    assert.deepEqual([...stereo.buffer.data[1]], [0, -.5, -.25, -1]);

    const mono = create(1, 8000, 3);
    copy(mono, [1, -1], 0);
    assert.deepEqual([...mono.buffer.data[0]], [1, -1, 0]);
});

test('restarting Web Audio cancels stale callbacks and preserves the actual device clock', t => {
    const previous = globalThis.AudioContext;
    t.after(() => { globalThis.AudioContext = previous; });
    globalThis.AudioContext = class {
        currentTime = 12;
        state = 'running';
        createGain() { return {gain: {}, connect() {}, disconnect() {}}; }
        createBufferSource() {
            return {
                connect() {}, disconnect() {},
                start(when, offset) { this.when = when; this.offset = offset; },
                stop() { this.stopped = true; }
            };
        }
        close() { this.closed = true; }
    };

    const output = {buffer: {}, leadIn: 1};
    const events = [];
    setVolume(output, .2);
    start(output, .75, error => events.push(['first', error]));
    const first = output.source;
    const late = first.onended;
    assert.equal(first.when, 12.25);
    assert.equal(first.offset, 0);
    assert.equal(output.gain.gain.value, .2);
    output.context.currentTime = 12.5;
    assert.equal(elapsed(output), .5);
    start(output, 2, error => events.push(['second', error]));
    late();
    assert.ok(first.stopped);
    assert.equal(first.onended, null);
    assert.equal(output.source.offset, 1);
    assert.equal(output.source.when, 12.5);
    output.source.onended();
    assert.deepEqual(events, [['second', '']]);
    stop(output);
    close(output);
    assert.ok(output.context.closed);
    assert.equal(output.buffer, null);
});
