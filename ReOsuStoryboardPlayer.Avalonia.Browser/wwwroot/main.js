import {dotnet} from './_framework/dotnet.js'
import {createPlaybackScheduler} from './playbackScheduler.js'
import * as videoExport from './videoExport.js'
import * as webAudio from './webAudio.js'

const is_browser = typeof window != "undefined";
if (!is_browser) throw new Error(`Expected to be running in a browser`);

const dotnetRuntime = await dotnet
    .withDiagnosticTracing(false)
    .withApplicationArgumentsFromQuery()
    .create();

const config = dotnetRuntime.getConfig();
dotnetRuntime.setModuleImports('videoExport', videoExport);
dotnetRuntime.setModuleImports('webAudio', webAudio);

const {getAssemblyExports} = await globalThis.getDotnetRuntime(0);
globalThis.setUncappedPlayback = createPlaybackScheduler(getAssemblyExports);

await dotnetRuntime.runMain(config.mainAssemblyName, [globalThis.location.href]);
