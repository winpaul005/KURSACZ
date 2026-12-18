// Voice playback for WebGL.
//
// Unity's WebGL audio copies an AudioClip into a Web Audio buffer when the clip starts playing,
// so samples written to the clip afterwards are never heard. Each voice stream therefore gets its
// own Web Audio node that is fed PCM as it arrives. To keep the AudioSource in charge of volume,
// mute, pause and 3D spatialization, that node is wired into the Unity audio channel of a silent
// looping "carrier" clip playing on the AudioSource. The channel is recognised by the carrier's
// unique sample count.
var PurrVoicePlaybackPlugin = {
	$PurrVoicePlayback: {
		streams: {},
		nextId: 1,
		ownContext: null,
		workletContext: null,
		workletState: 0, // 0 = not loaded, 1 = loading, 2 = ready, 3 = unavailable
		workletWaiters: [],
		boundOnce: false,
		warnedDirect: false,

		// Jitter buffer + resampler. Runs inside the AudioWorklet (through toString), so it must
		// not reference anything outside of its own body. The worklet source is a string that a
		// minifier can't see into, so every name it shares with this code (the core's methods,
		// the stats fields and the t/d/r/p/c messages) is quoted to keep it from being renamed.
		createCore: function (outRate) {
			var buffer = null;
			var capacity = 0;
			var written = 0;
			var read = 0;
			var inRate = 0;
			var target = 0;
			var playing = false;
			var idleFrames = 0;
			var idleLimit = 0;
			var underruns = 0;
			var preBufferSeconds = 0.2;
			var capacitySeconds = 1;

			function configure(rate) {
				inRate = rate;
				capacity = Math.ceil(rate * Math.max(capacitySeconds, preBufferSeconds * 3, 0.5));
				buffer = new Float32Array(capacity);
				written = 0;
				read = 0;
				playing = false;
				idleFrames = 0;
				target = Math.max(2, Math.floor(rate * preBufferSeconds));
				idleLimit = Math.ceil(outRate * preBufferSeconds);
			}

			return {
				'setup': function (preBuffer, capacityInSeconds) {
					preBufferSeconds = preBuffer;
					capacitySeconds = capacityInSeconds;
					if (inRate > 0) configure(inRate);
				},

				'push': function (data, rate) {
					if (rate <= 0) return;
					if (rate !== inRate || !buffer) configure(rate);

					var count = data.length;
					var offset = 0;
					if (count > capacity) {
						offset = count - capacity;
						count = capacity;
					}

					var writeIndex = written % capacity;
					var first = Math.min(count, capacity - writeIndex);
					buffer.set(data.subarray(offset, offset + first), writeIndex);
					if (first < count) buffer.set(data.subarray(offset + first, offset + count), 0);

					written += count;
					if (written - read > capacity) read = written - capacity;
					idleFrames = 0;
				},

				'stats': function () {
					return {
						'playing': playing,
						'bufferedSeconds': inRate > 0 ? (written - read) / inRate : 0,
						'sampleRate': inRate,
						'receivedSamples': written,
						'underruns': underruns
					};
				},

				'pull': function (out) {
					var count = out.length;
					var i = 0;

					if (buffer) {
						var available = written - read;

						// Wait for the pre-buffer, or play what is there when the talker went quiet
						// before filling it.
						if (!playing && (available >= target || (available > 1 && idleFrames >= idleLimit)))
							playing = true;

						idleFrames += count;

						if (playing) {
							var speed = 1;
							var lag = available / target;
							if (lag > 2.5) {
								read = written - target;
							} else if (lag > 1.1) {
								var t = (lag - 1.1) / 0.7;
								speed = 1 + 0.05 * (t > 1 ? 1 : t);
							}

							var step = inRate / outRate * speed;
							for (; i < count; i++) {
								if (written - read <= 1) {
									playing = false;
									read = written;
									underruns++;
									break;
								}

								var position = Math.floor(read);
								var index = position % capacity;
								var next = index + 1 === capacity ? 0 : index + 1;
								var sample = buffer[index];
								out[i] = sample + (buffer[next] - sample) * (read - position);
								read += step;
							}
						}
					}

					for (; i < count; i++) out[i] = 0;
				}
			};
		},

		unityAudio: function () {
			return typeof WEBAudio !== 'undefined' && WEBAudio && WEBAudio.audioContext ? WEBAudio : null;
		},

		getContext: function () {
			var P = PurrVoicePlayback;
			var unity = P.unityAudio();
			if (unity) return unity.audioContext;

			// Unity audio is disabled in this build, so there is no shared context to use.
			if (!P.ownContext) {
				var Ctor = window.AudioContext || window.webkitAudioContext;
				if (!Ctor) return null;

				var ctx = P.ownContext = new Ctor();
				var resume = function () {
					if (ctx.state === 'suspended') ctx.resume();
				};
				window.addEventListener('mousedown', resume);
				window.addEventListener('touchstart', resume);
				window.addEventListener('keydown', resume);
			}

			return P.ownContext;
		},

		loadWorklet: function (ctx, callback) {
			var P = PurrVoicePlayback;
			if (P.workletContext !== ctx) {
				P.workletContext = ctx;
				P.workletState = 0;
				P.workletWaiters = [];
			}

			if (P.workletState === 2) { callback(true); return; }
			if (P.workletState === 3) { callback(false); return; }

			P.workletWaiters.push(callback);
			if (P.workletState === 1) return;

			var finish = function (ok) {
				P.workletState = ok ? 2 : 3;
				var waiters = P.workletWaiters;
				P.workletWaiters = [];
				for (var i = 0; i < waiters.length; i++) waiters[i](ok);
			};

			if (!ctx.audioWorklet || typeof AudioWorkletNode === 'undefined') {
				finish(false);
				return;
			}

			P.workletState = 1;

			try {
				// A minifier may have turned the property into a method shorthand.
				var core = P.createCore.toString();
				if (!/^\s*(function\b|\()/.test(core)) core = 'function ' + core.replace(/^[^(]*/, '');

				var source =
					'var createCore=(' + core + ');' +
					'class PurrVoiceStreamProcessor extends AudioWorkletProcessor{' +
					'constructor(){super();var self=this;this.alive=true;this.core=createCore(sampleRate);' +
					'this.port.onmessage=function(e){var m=e.data;' +
					'if(m.t===0)self.core.push(m.d,m.r);' +
					'else if(m.t===1)self.core.setup(m.p,m.c);' +
					'else if(m.t===3)self.port.postMessage(self.core.stats());' +
					'else self.alive=false;};}' +
					'process(inputs,outputs){var out=outputs[0];if(!out||!out.length)return this.alive;' +
					'this.core.pull(out[0]);for(var i=1;i<out.length;i++)out[i].set(out[0]);return this.alive;}}' +
					'registerProcessor("purr-voice-stream",PurrVoiceStreamProcessor);';

				var url = URL.createObjectURL(new Blob([source], { type: 'application/javascript' }));
				ctx.audioWorklet.addModule(url).then(function () {
					URL.revokeObjectURL(url);
					finish(true);
				}, function (err) {
					URL.revokeObjectURL(url);
					console.warn('[PurrVoice] AudioWorklet unavailable, using ScriptProcessor for playback.', err);
					finish(false);
				});
			} catch (err) {
				console.warn('[PurrVoice] AudioWorklet unavailable, using ScriptProcessor for playback.', err);
				finish(false);
			}
		},

		createNode: function (st) {
			var P = PurrVoicePlayback;

			P.loadWorklet(st.ctx, function (ok) {
				if (st.dead) return;

				var node = null;
				if (ok) {
					try {
						node = new AudioWorkletNode(st.ctx, 'purr-voice-stream', {
							numberOfInputs: 0,
							numberOfOutputs: 1,
							outputChannelCount: [1]
						});
						node.port.onmessage = function (e) { st.stats = e.data; };
						node.port.postMessage({ 't': 1, 'p': st.preBuffer, 'c': st.capacity });
					} catch (err) {
						console.warn('[PurrVoice] Failed to create AudioWorkletNode, using ScriptProcessor.', err);
						node = null;
					}
				}

				if (!node) {
					// Runs on the main thread, so it can crackle when the game hitches.
					st.core = P.createCore(st.ctx.sampleRate);
					st.core['setup'](st.preBuffer, st.capacity);
					node = st.ctx.createScriptProcessor(1024, 1, 1);
					node.onaudioprocess = function (e) {
						st.core['pull'](e.outputBuffer.getChannelData(0));
					};
				}

				st.node = node;

				var pending = st.pending;
				st.pending = null;
				for (var i = 0; i < pending.length; i++) P.send(st, pending[i].d, pending[i].r);
			});
		},

		send: function (st, data, rate) {
			if (st.core) st.core['push'](data, rate);
			else st.node.port.postMessage({ 't': 0, 'd': data, 'r': rate }, [data.buffer]);
		},

		// Debug helper: refreshes st.stats for every stream (asynchronously for worklets).
		refreshStats: function () {
			var P = PurrVoicePlayback;
			for (var id in P.streams) {
				var st = P.streams[id];
				if (st.core) st.stats = st.core['stats']();
				else if (st.node) st.node.port.postMessage({ 't': 3 });
			}
		},

		isCarrier: function (st, channel) {
			var source = channel && channel.gain && channel.source;
			if (!source) return false;

			var buffer = source.buffer;
			if (!buffer || buffer.length !== st.carrierLength) return false;

			if (buffer.purrVoiceMarker === undefined)
				buffer.purrVoiceMarker = buffer.getChannelData(0)[0];
			return buffer.purrVoiceMarker === st.carrierMarker;
		},

		findChannel: function (st) {
			var P = PurrVoicePlayback;
			var unity = P.unityAudio();
			if (!unity || !unity.audioInstances) return null;

			if (P.isCarrier(st, st.channel)) return st.channel;

			var instances = unity.audioInstances;
			for (var key in instances) {
				if (P.isCarrier(st, instances[key])) return instances[key];
			}

			return null;
		},

		disconnect: function (st) {
			if (st.connected) {
				try { st.node.disconnect(); } catch (err) { }
			}

			st.connected = false;
			st.direct = false;
			st.boundSource = null;
		}
	},

	PurrVoice_PlaybackCreate: function (preBufferSeconds, capacitySeconds, carrierLength, carrierMarker) {
		var P = PurrVoicePlayback;
		var ctx = P.getContext();
		if (!ctx) {
			console.error('[PurrVoice] Web Audio is not available, voice playback is disabled.');
			return 0;
		}

		var id = P.nextId++;
		var st = {
			ctx: ctx,
			node: null,
			core: null,
			pending: [],
			preBuffer: preBufferSeconds,
			capacity: capacitySeconds,
			carrierLength: carrierLength,
			carrierMarker: carrierMarker,
			channel: null,
			boundSource: null,
			bound3D: false,
			connected: false,
			direct: false,
			directGain: null,
			stats: null,
			unboundSince: -1,
			dead: false
		};

		P.streams[id] = st;
		P.createNode(st);

		// Reachable as unityInstance.Module.purrVoicePlayback, for debugging from the console.
		Module['purrVoicePlayback'] = P;
		return id;
	},

	PurrVoice_PlaybackWrite: function (id, samplesPtr, offset, count, sampleRate) {
		var P = PurrVoicePlayback;
		var st = P.streams[id];
		if (!st || count <= 0) return;

		var start = (samplesPtr >>> 2) + offset;
		var data = new Float32Array(count);
		data.set(HEAPF32.subarray(start, start + count));

		if (!st.node) {
			// The worklet module is still loading.
			if (st.pending.length < 64) st.pending.push({ d: data, r: sampleRate });
			return;
		}

		P.send(st, data, sampleRate);
	},

	// Returns 0 when silent, 1 when playing through the AudioSource, 2 when playing directly to
	// the output (no spatialization).
	PurrVoice_PlaybackSync: function (id, shouldPlay, fallbackVolume) {
		var P = PurrVoicePlayback;
		var st = P.streams[id];
		if (!st || !st.node) return 0;

		var channel = shouldPlay ? P.findChannel(st) : null;
		if (channel) {
			var source = channel.source;
			st.channel = channel;
			st.unboundSince = -1;
			P.boundOnce = true;

			// Unity swaps a paused source for a mock object.
			if (source.isPausedMockNode) {
				if (st.connected) P.disconnect(st);
				return 0;
			}

			var is3D = channel.spatialBlendLevel > 0;
			if (st.boundSource !== source || st.bound3D !== is3D || st.direct) {
				P.disconnect(st);

				// Same routing Unity uses for the channel's own source node.
				if (is3D) {
					st.node.connect(channel.spatialBlendDryGain);
					st.node.connect(channel.spatialBlendWetGain);
				} else {
					st.node.connect(channel.gain);
				}

				st.connected = true;
				st.boundSource = source;
				st.bound3D = is3D;
			}

			return 1;
		}

		st.channel = null;
		if (st.connected && !st.direct) P.disconnect(st);

		if (!shouldPlay) {
			if (st.connected) P.disconnect(st);
			st.unboundSince = -1;
			return 0;
		}

		// No carrier channel. That is expected while the AudioSource is stopped or the context has
		// not been unlocked yet. Only when Unity audio is missing, or its internals never matched,
		// play straight to the output so voices are at least audible.
		var unity = P.unityAudio();
		if (unity) {
			if (P.boundOnce || st.ctx.state !== 'running') return st.direct ? 2 : 0;

			if (st.unboundSince < 0) st.unboundSince = st.ctx.currentTime;
			if (st.ctx.currentTime - st.unboundSince < 1) return st.direct ? 2 : 0;
		}

		if (!st.direct) {
			if (!st.directGain) {
				st.directGain = st.ctx.createGain();
				st.directGain.connect(st.ctx.destination);
			}

			st.node.connect(st.directGain);
			st.connected = true;
			st.direct = true;

			if (unity && !P.warnedDirect) {
				P.warnedDirect = true;
				console.warn('[PurrVoice] Could not find the AudioSource channel in Unity\'s WebGL audio. ' +
					'Voices play without spatialization.');
			}
		}

		if (st.directGain.gain.value !== fallbackVolume) st.directGain.gain.value = fallbackVolume;
		return 2;
	},

	PurrVoice_PlaybackDestroy: function (id) {
		var P = PurrVoicePlayback;
		var st = P.streams[id];
		if (!st) return;

		delete P.streams[id];
		st.dead = true;

		if (st.node) {
			try { st.node.disconnect(); } catch (err) { }

			if (st.core) {
				st.node.onaudioprocess = null;
			} else {
				st.node.port.postMessage({ 't': 2 });
				st.node.port.close();
			}
		}

		if (st.directGain) st.directGain.disconnect();
	}
};

autoAddDeps(PurrVoicePlaybackPlugin, '$PurrVoicePlayback');
mergeInto(LibraryManager.library, PurrVoicePlaybackPlugin);
