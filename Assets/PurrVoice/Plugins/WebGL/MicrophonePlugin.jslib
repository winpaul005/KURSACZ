var PurrVoicePlugin = {
	PurrVoice_RequestPermission: function() {
		var goName = "PurrMicrophone";

		if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
			SendMessage(goName, "OnMicPermission", 0);
			return;
		}

		// Reports later changes (the user flips the site permission). Optional: browsers without the Permissions
		// API, or without the 'microphone' name in it (older Safari, Firefox), still get the getUserMedia answer.
		var watchPermission = function() {
			if (!navigator.permissions || !navigator.permissions.query)
				return;

			try {
				navigator.permissions.query({ name: 'microphone' }).then(function(result) {
					result.onchange = function() {
						var granted = result.state === 'granted' ? 1 : 0;
						SendMessage(goName, "OnMicPermission", granted);
					};
				}).catch(function(err) { });
			} catch (err) { }
		};

		navigator.mediaDevices.getUserMedia({ audio: true }).then(function(stream) {
			// Only the permission was needed, release the microphone again.
			stream.getTracks().forEach(function(track) { track.stop(); });
			SendMessage(goName, "OnMicPermission", 1);
			watchPermission();
		}).catch(function(err) {
			SendMessage(goName, "OnMicPermission", 0);
			watchPermission();
		});
	},

	PurrVoice_EnumerateDevices: function() {
		var goName = "PurrMicrophone";

		if (!navigator.mediaDevices || !navigator.mediaDevices.enumerateDevices) {
			SendMessage(goName, "OnMicDevices", "{\"items\":[]}");
			return;
		}

		navigator.mediaDevices.enumerateDevices().then(function(devices) {
			var mics = devices.filter(function(d) {
				return d.kind === "audioinput";
			});

			var result = {
				items: mics.map(function (d) {
					return {
						id: d.deviceId,
						displayName: d.label || ""
					};
				})
			};

			SendMessage(goName, "OnMicDevices", JSON.stringify(result));
		}).catch(function(err) {
			// Handle error
		});
	},

	PurrVoice_StartRecording: function(deviceIdPtr, sampleRate, functionPtr) {
		var goName = "PurrMicrophone";
		var deviceId = UTF8ToString(deviceIdPtr);

		if (window._purrVoiceStreams === undefined)
			window._purrVoiceStreams = {};

		if (window._purrVoiceRecorders === undefined)
			window._purrVoiceRecorders = {};

		if (window._purrVoiceAudioCtxs === undefined)
			window._purrVoiceAudioCtxs = {};

		if (window._purrVoiceBuffers === undefined)
			window._purrVoiceBuffers = {};

		if (window._purrVoiceSessions === undefined)
			window._purrVoiceSessions = {};

		// Already recording (or starting): a second capture would leak its AudioContext.
		if (window._purrVoiceSessions[deviceId])
			return;

		// Each start is a session; stopping ends it, so a microphone that opens after the stop is closed again.
		var session = {};
		window._purrVoiceSessions[deviceId] = session;
		var sessionActive = function() {
			return window._purrVoiceSessions[deviceId] === session;
		};

		var failed = function(err) {
			console.error("[PurrVoice] Could not open microphone", deviceId, err);
			if (!sessionActive()) return;
			delete window._purrVoiceSessions[deviceId];
			SendMessage(goName, "OnMicStartFailed", deviceId);
		};

		var getStream = function(callback) {
			if (window._purrVoiceStreams[deviceId]) {
				callback(window._purrVoiceStreams[deviceId]);
				return;
			}
			if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
				failed("getUserMedia is not available");
				return;
			}
			navigator.mediaDevices.getUserMedia({
				audio: { deviceId: { exact: deviceId } }
			}).then(function(stream) {
				if (!sessionActive()) {
					// Stopped while the browser was asking: release the microphone right away.
					stream.getTracks().forEach(function(track) { track.stop(); });
					return;
				}
				window._purrVoiceStreams[deviceId] = stream;
				callback(stream);
			}).catch(failed);
		};

		getStream(function(stream) {
			// Create AudioContext with default sample rate (matches stream)
			var audioCtx = new (window.AudioContext || window.webkitAudioContext)();
			// Optionally, log the actual sample rate:
			// console.log("AudioContext sample rate:", audioCtx.sampleRate);

			var source = audioCtx.createMediaStreamSource(stream);

			window._purrVoiceAudioCtxs[deviceId] = audioCtx;

			var deliver = function(input) {
				var byteLength = input.length * 4; // 4 bytes per float
				var ptr = window._purrVoiceBuffers[deviceId];
				if (!ptr) {
					ptr = _malloc(byteLength);
					window._purrVoiceBuffers[deviceId] = ptr;
				} else if (window._purrVoiceBuffers[deviceId + "_size"] !== byteLength) {
					_free(ptr);
					ptr = _malloc(byteLength);
					window._purrVoiceBuffers[deviceId] = ptr;
				}
				window._purrVoiceBuffers[deviceId + "_size"] = byteLength;

				HEAPF32.set(input, ptr >>> 2);

				// The id is the same for every chunk: written once, freed when recording stops.
				var deviceIdPtr = window._purrVoiceBuffers[deviceId + "_id"];
				if (!deviceIdPtr) {
					var idSize = lengthBytesUTF8(deviceId) + 1;
					deviceIdPtr = _malloc(idSize);
					stringToUTF8(deviceId, deviceIdPtr, idSize);
					window._purrVoiceBuffers[deviceId + "_id"] = deviceIdPtr;
				}

				{{{ makeDynCall('viiii', 'functionPtr') }}}(ptr, input.length, audioCtx.sampleRate, deviceIdPtr);
			};

			// The context was closed (recording stopped) while the capture module was loading.
			var stillRecording = function() {
				return window._purrVoiceAudioCtxs[deviceId] === audioCtx;
			};

			// Fallback: captures on the main thread, so audio is lost whenever a frame runs long.
			var useScriptProcessor = function() {
				if (!stillRecording()) return;

				var recorder = audioCtx.createScriptProcessor(2048, 1, 1);
				recorder.onaudioprocess = function(e) {
					deliver(e.inputBuffer.getChannelData(0));
				};

				source.connect(recorder);
				recorder.connect(audioCtx.destination);
				window._purrVoiceRecorders[deviceId] = recorder;
			};

			if (audioCtx.state === "suspended") {
				audioCtx.resume();
			}

			if (!audioCtx.audioWorklet || typeof AudioWorkletNode === "undefined") {
				useScriptProcessor();
				return;
			}

			// Captures on the audio thread in 20 ms chunks; they queue up while the game is busy.
			var workletSource =
				'class PurrVoiceCaptureProcessor extends AudioWorkletProcessor{' +
				'constructor(){super();this.chunk=new Float32Array(Math.round(sampleRate/50));this.filled=0;}' +
				'process(inputs){var input=inputs[0]&&inputs[0][0];if(!input)return true;var offset=0;' +
				'while(offset<input.length){var n=Math.min(input.length-offset,this.chunk.length-this.filled);' +
				'this.chunk.set(input.subarray(offset,offset+n),this.filled);this.filled+=n;offset+=n;' +
				'if(this.filled===this.chunk.length){this.port.postMessage(this.chunk,[this.chunk.buffer]);' +
				'this.chunk=new Float32Array(this.filled);this.filled=0;}}return true;}}' +
				'registerProcessor("purr-voice-capture",PurrVoiceCaptureProcessor);';

			var url = URL.createObjectURL(new Blob([workletSource], { type: "application/javascript" }));
			audioCtx.audioWorklet.addModule(url).then(function() {
				URL.revokeObjectURL(url);
				if (!stillRecording()) return;

				var recorder = new AudioWorkletNode(audioCtx, "purr-voice-capture", {
					numberOfInputs: 1,
					numberOfOutputs: 1,
					channelCount: 1,
					channelCountMode: "explicit"
				});
				recorder.port.onmessage = function(e) {
					if (stillRecording()) deliver(e.data);
				};

				// Its output stays silent; the connection only keeps the node processing.
				source.connect(recorder);
				recorder.connect(audioCtx.destination);
				window._purrVoiceRecorders[deviceId] = recorder;
			}).catch(function(err) {
				URL.revokeObjectURL(url);
				console.warn("[PurrVoice] AudioWorklet capture unavailable, using ScriptProcessor.", err);
				useScriptProcessor();
			});
		});
	},

	PurrVoice_StopRecording: function(deviceIdPtr) {
		if (window._purrVoiceStreams === undefined) {
			window._purrVoiceStreams = {};
		}
		if (window._purrVoiceRecorders === undefined) {
			window._purrVoiceRecorders = {};
		}
		if (window._purrVoiceAudioCtxs === undefined) {
			window._purrVoiceAudioCtxs = {};
		}

		var deviceId = UTF8ToString(deviceIdPtr);

		// Ends the session: a getUserMedia still pending for it releases the microphone when it resolves.
		if (window._purrVoiceSessions !== undefined)
			delete window._purrVoiceSessions[deviceId];

		var recorder = window._purrVoiceRecorders[deviceId];
		if (recorder) {
			if (recorder.port) recorder.port.close();
			recorder.onaudioprocess = null;
			recorder.disconnect();
			delete window._purrVoiceRecorders[deviceId];
		}
		var audioCtx = window._purrVoiceAudioCtxs[deviceId];
		if (audioCtx) {
			audioCtx.close();
			delete window._purrVoiceAudioCtxs[deviceId];
		}
		var stream = window._purrVoiceStreams[deviceId];
		if (stream) {
			stream.getTracks().forEach(function(track) { track.stop(); });
			delete window._purrVoiceStreams[deviceId];
		}

		// Nothing delivers for this device any more (the recorder is disconnected, the context closed).
		var buffers = window._purrVoiceBuffers;
		if (buffers !== undefined) {
			if (buffers[deviceId]) _free(buffers[deviceId]);
			if (buffers[deviceId + "_id"]) _free(buffers[deviceId + "_id"]);
			delete buffers[deviceId];
			delete buffers[deviceId + "_size"];
			delete buffers[deviceId + "_id"];
		}
	}
};

mergeInto(LibraryManager.library, PurrVoicePlugin);
