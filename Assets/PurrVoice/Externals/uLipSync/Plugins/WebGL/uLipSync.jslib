// PurrVoice: names prefixed (upstream: $uLipSync, OnLoad) so this copy can't collide with the uLipSync package or
// another plugin in the same WebGL build.
const PurrVoice_uLipSyncPlugin =
{
    $PurrVoice_uLipSync:
    {
        unityCsharpCallback: null,
        resumeEventNames: ['keydown', 'mousedown', 'touchstart'],
        userEventCallback: function() {
            {{{ makeDynCall('v', 'PurrVoice_uLipSync.unityCsharpCallback') }}}();
            for (const ev of PurrVoice_uLipSync.resumeEventNames) {
                window.removeEventListener(ev, PurrVoice_uLipSync.userEventCallback);
            }
        }
    },

    PurrVoice_uLipSync_OnLoad: function(callback) {
        if (WEBAudio.audioContext.state !== 'suspended') return;
        PurrVoice_uLipSync.unityCsharpCallback = callback;
        for (const ev of PurrVoice_uLipSync.resumeEventNames) {
            window.addEventListener(ev, PurrVoice_uLipSync.userEventCallback);
        }
    },
};

autoAddDeps(PurrVoice_uLipSyncPlugin, '$PurrVoice_uLipSync');
mergeInto(LibraryManager.library, PurrVoice_uLipSyncPlugin);
