// The managed player owns the timeline. Only the PCM buffer and device live here.
export function create(channels, sampleRate, frames) {
    const buffer = new AudioBuffer({numberOfChannels: channels, sampleRate, length: frames});
    return {buffer, volume: 1, leadIn: 0};
}

export function write(output, pcm, offset) {
    // The .NET MemoryView expires when this function returns.
    const block = new Float32Array(pcm.slice().buffer);
    const buffer = output.buffer;
    const channels = buffer.numberOfChannels;
    for (let channel = 0; channel < channels; ++channel) {
        const target = buffer.getChannelData(channel);
        let frame = offset;
        for (let i = channel; i < block.length; i += channels)
            target[frame++] = block[i];
    }
}

export async function decode(encoded, leadIn) {
    const decoder = new OfflineAudioContext(2, 1, 48000);
    const buffer = await decoder.decodeAudioData(encoded.buffer);
    return {buffer, duration: buffer.duration, volume: 1, leadIn};
}

export function start(output, offset, ended) {
    stop(output);
    // Create the device on the first play gesture so the browser can unlock audio.
    if (!output.context) {
        output.context = new AudioContext();
        output.gain = output.context.createGain();
        output.gain.connect(output.context.destination);
        output.gain.gain.value = output.volume;
    }
    const context = output.context;
    const source = context.createBufferSource();
    source.buffer = output.buffer;
    source.connect(output.gain);
    const finish = error => {
        if (output.source !== source) return;
        output.source = null;
        source.onended = null;
        source.disconnect();
        ended(error);
    };
    output.source = source;
    source.onended = () => finish('');
    output.started = context.currentTime;
    // Only native decoder fallback tracks need their lead-in scheduled separately.
    source.start(output.started + Math.max(0, output.leadIn - offset), Math.max(0, offset - output.leadIn));
    if (context.state !== 'running')
        context.resume().catch(error => finish(String(error)));
}

export function elapsed(output) {
    return output.context.currentTime - output.started;
}

export function setVolume(output, value) {
    output.volume = value;
    if (output.gain) output.gain.gain.value = value;
}

export function stop(output) {
    const source = output.source;
    if (!source) return;
    output.source = null;
    source.onended = null;
    source.stop();
    source.disconnect();
}

export function close(output) {
    stop(output);
    output.gain?.disconnect();
    output.context?.close();
    output.buffer = null;
}
