/**
 * @name VRChatBridge
 * @author DerAgent100
 * @description Steuert Mute, Deafen, Voice-Channels und Anrufe aus VRChat (braucht die VRChatBridge-Brücke).
 * @version 1.2.1
 * @source https://github.com/DerAgent100/vrchat-discord-bridge
 */

const NAME = "VRChatBridge";
const RELEASE = "https://github.com/DerAgent100/vrchat-discord-bridge/releases/latest/download/VRChatBridge-Setup.exe";
const VOICE_TYPES = [2, 13];
const SLOTS = [1, 2, 3, 4, 5, 6, 7, 8];

const CSS = `
.vrcb { background:#0f1417; color:#d8f3ee; border-radius:12px; padding:14px 16px; font:13px/1.5 Consolas,monospace; }
.vrcb-grid { display:grid; grid-template-columns:repeat(3,1fr); gap:6px; margin-bottom:12px; }
.vrcb-box { border:1px solid #1f6f66; border-radius:6px; padding:8px; }
.vrcb-ok { color:#4fe3cc; } .vrcb-warn { color:#ff9d7a; } .vrcb-dim { color:#7a9a95; }
.vrcb-row { display:flex; justify-content:space-between; gap:8px; padding:3px 0; border-top:1px solid #1f3d3a; }
.vrcb button { background:none; border:1px solid #1f6f66; border-radius:4px; color:#4fe3cc; font:inherit; cursor:pointer; padding:0 8px; }
.vrcb-toast { position:fixed; right:24px; bottom:96px; z-index:10000; background:#0f1417; color:#4fe3cc; border:1px solid #1f6f66; border-radius:4px; padding:6px 14px; font:13px Consolas,monospace; pointer-events:none; }
`;

module.exports = class VRChatBridge {
    start() {
        const { Webpack } = BdApi;
        this.stores = {
            media: Webpack.getStore("MediaEngineStore"),
            channel: Webpack.getStore("ChannelStore"),
            guild: Webpack.getStore("GuildStore"),
            selected: Webpack.getStore("SelectedChannelStore"),
            call: Webpack.getStore("CallStore"),
            user: Webpack.getStore("UserStore"),
            guildChannels: Webpack.getStore("GuildChannelStore"),
            streaming: Webpack.getStore("ApplicationStreamingStore")
        };
        this.audio = Webpack.getByKeys("toggleSelfMute", "toggleSelfDeaf");
        this.dispatcher = Webpack.getByKeys("dispatch", "subscribe");
        this.voice = Webpack.getByKeys("selectVoiceChannel", "selectChannel");
        this.ringing = Webpack.getByKeys("ring", "stopRinging");
        this.video = Webpack.getByKeys("setVideoEnabled");
        this.streamActions = Webpack.getByKeys("stopStream");

        this.favorites = BdApi.Data.load(NAME, "favorites") || {};
        this.toasts = BdApi.Data.load(NAME, "toasts") ?? true;
        this.log = [];
        this.vrchat = false;
        this.running = true;
        this.timers = new Set();

        BdApi.DOM.addStyle(NAME, CSS);
        this.onMedia = () => this.sendState();
        this.stores.media.addChangeListener(this.onMedia);
        this.unpatch = BdApi.ContextMenu.patch("channel-context", (tree, props) => this.addMenu(tree, props));
        this.connect();
        this.offerInstall();
    }

    stop() {
        this.running = false;
        clearTimeout(this.retry);
        clearTimeout(this.toastTimer);
        this.timers.forEach(clearTimeout);
        this.socket?.close();
        this.stores.media.removeChangeListener(this.onMedia);
        this.unpatch?.();
        this.toastNode?.remove();
        BdApi.DOM.removeStyle(NAME);
    }

    // ---- Erste Installation der Brücke ----

    offerInstall() {
        const path = require("path");
        const local = path.join(BdApi.Plugins.folder, "..", "..", "..", "Local");
        const installed = path.join(local, "Programs", "VRChatBridge", "VRChatBridge.exe");
        if (require("fs").existsSync(installed)) return;
        BdApi.UI.showConfirmationModal(
            "VRChat-Brücke installieren?",
            "Das Plugin braucht ein Zusatzprogramm. Es wird von GitHub geladen (ca. 60 MB), installiert, startet mit Windows und aktualisiert sich danach selbstständig im Hintergrund.",
            { confirmText: "Installieren", cancelText: "Nicht jetzt", onConfirm: () => this.install(path.join(local, "Temp")) }
        );
    }

    async install(folder) {
        const toast = (text, type = "info") => BdApi.UI.showToast(text, { type, timeout: 8000 });
        const download = async url => {
            const response = await BdApi.Net.fetch(url, { timeout: 600000 });
            if (!response.ok) throw new Error(`Download fehlgeschlagen (${response.status})`);
            return response.arrayBuffer();
        };
        try {
            toast("VRChat-Brücke wird geladen …");
            const expected = new TextDecoder().decode(await download(`${RELEASE}.sha256`)).trim().split(/\s+/)[0].toLowerCase();
            const data = await download(RELEASE);
            const hash = Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256", data)), b => b.toString(16).padStart(2, "0")).join("");
            if (hash !== expected) throw new Error("Prüfsumme stimmt nicht");
            const file = require("path").join(folder, "VRChatBridge-Setup.exe");
            require("fs").writeFileSync(file, new Uint8Array(data));
            await this.launch(file);
        } catch (error) {
            console.error(`[${NAME}]`, error);
            toast(`Installation fehlgeschlagen: ${error.message}`, "error");
        }
    }

    // BetterDiscord schränkt das Starten von Programmen ein: Wege probieren, sonst selbst starten lassen.
    async launch(file) {
        try {
            require("child_process").spawn(file, ["--install"], { detached: true, stdio: "ignore" }).unref();
            return BdApi.UI.showToast("VRChat-Brücke wird installiert", { type: "success" });
        } catch (error) {
            console.warn(`[${NAME}] Direktstart nicht möglich:`, error.message);
        }
        BdApi.UI.showConfirmationModal(
            "Ein Klick fehlt noch",
            `Discord darf das Programm nicht selbst starten. Öffne diese Datei per Doppelklick, sie installiert sich dann:\n\n${file}`,
            {
                confirmText: "Ordner öffnen",
                cancelText: "Schließen",
                onConfirm: () => require("electron").shell?.openPath?.(require("path").dirname(file))
            }
        );
    }

    // ---- Verbindung zur Brücke ----

    connect() {
        if (!this.running) return;
        const again = () => {
            clearTimeout(this.retry);
            this.retry = setTimeout(() => this.connect(), 3000);
        };
        let link;
        try {
            const path = require("path");
            const file = path.join(BdApi.Plugins.folder, "..", "data", "VRChatBridge.link.json");
            link = JSON.parse(require("fs").readFileSync(file, "utf8"));
        } catch {
            return again(); // Brücke läuft noch nicht
        }

        const socket = new WebSocket(`ws://127.0.0.1:${link.port}/?token=${link.token}`);
        this.socket = socket;
        socket.onopen = () => {
            this.lastState = null;
            this.note("Brücke verbunden");
            // Favoriten aus Version 1.0 einmalig an die Brücke übergeben.
            this.send({ type: "import", favorites: this.favorites, toasts: this.toasts });
            this.sendState();
            this.sendChannels();
        };
        socket.onmessage = event => {
            try {
                this.handle(JSON.parse(event.data));
            } catch (error) {
                console.error(`[${NAME}]`, error);
                this.note("Fehler, siehe Konsole");
            }
        };
        socket.onclose = () => {
            if (!this.running || this.socket !== socket) return;
            this.socket = null;
            this.vrchat = false;
            this.render();
            again();
        };
    }

    get connected() {
        return this.socket?.readyState === WebSocket.OPEN;
    }

    sendState() {
        if (!this.connected) return;
        const state = {
            type: "state",
            mute: this.stores.media.isSelfMute(),
            deafen: this.stores.media.isSelfDeaf(),
            camera: !!this.stores.media.isVideoEnabled?.()
        };
        const text = JSON.stringify(state);
        if (text !== this.lastState) {
            this.lastState = text;
            this.socket.send(text);
        }
        this.render();
    }

    send(message) {
        if (this.connected) this.socket.send(JSON.stringify(message));
    }

    sendChannels() {
        const list = [];
        for (const guild of Object.values(this.stores.guild.getGuilds())) {
            for (const { channel } of this.stores.guildChannels?.getChannels(guild.id)?.VOCAL ?? []) {
                list.push({ id: channel.id, label: `${channel.name} · ${guild.name}` });
            }
        }
        this.send({ type: "channels", list });
    }

    // ---- Befehle aus VRChat ----

    handle(message) {
        if (message.type === "vrchat") {
            if (message.connected !== this.vrchat) {
                this.vrchat = message.connected;
                this.note(message.connected ? "VRChat verbunden" : "VRChat getrennt");
            }
            return;
        }
        if (message.type === "settings") {
            // Die Brücke ist die führende Stelle; hier nur eine Kopie für die Anzeige.
            if (!message.imported) return;
            this.favorites = message.favorites;
            this.toasts = message.toasts;
            BdApi.Data.save(NAME, "favorites", this.favorites);
            BdApi.Data.save(NAME, "toasts", this.toasts);
            return this.render();
        }
        if (message.type === "requestChannels") return this.sendChannels();
        if (message.type !== "cmd") return;

        switch (message.cmd) {
            case "mute":
                if (this.stores.media.isSelfMute() !== message.value) {
                    this.toggle("toggleSelfMute", "AUDIO_TOGGLE_SELF_MUTE");
                    this.announce(message.value ? "Mute an" : "Mute aus");
                }
                break;
            case "deafen":
                if (this.stores.media.isSelfDeaf() !== message.value) {
                    this.toggle("toggleSelfDeaf", "AUDIO_TOGGLE_SELF_DEAF");
                    this.announce(message.value ? "Deafen an" : "Deafen aus");
                }
                break;
            case "ptt":
                // Halten = Mikro offen, loslassen = stumm.
                if (this.stores.media.isSelfMute() === message.value) {
                    this.toggle("toggleSelfMute", "AUDIO_TOGGLE_SELF_MUTE");
                    this.announce(message.value ? "Sprechen" : "Stumm");
                }
                break;
            case "camera":
                this.setCamera(message.value);
                break;
            case "streamstop":
                this.stopStream();
                break;
            case "hangup":
                if (!this.stores.selected.getVoiceChannelId()) return;
                this.voice.selectVoiceChannel(null);
                this.announce("Aufgelegt");
                break;
            case "fav":
                this.joinFavorite(message.slot);
                break;
            case "call":
                this.answer(message.accept);
                break;
        }
    }

    toggle(method, action) {
        if (this.audio?.[method]) this.audio[method]();
        else this.dispatcher.dispatch({ type: action, context: "default", syncRemote: true });
    }

    setCamera(on) {
        const enabled = () => !!this.stores.media.isVideoEnabled?.();
        if (enabled() === on) return;
        if (!this.stores.selected.getVoiceChannelId()) return this.announce("Kamera: kein Voice-Channel");
        if (this.video?.setVideoEnabled) this.video.setVideoEnabled(on);
        else this.dispatcher.dispatch({ type: "MEDIA_ENGINE_SET_VIDEO_ENABLED", enabled: on });
        // Undokumentierte Funktion: Ergebnis nachprüfen statt Erfolg zu behaupten.
        this.verify(() => enabled() === on, on ? "Kamera an" : "Kamera aus", "Kamera nicht umschaltbar");
    }

    stopStream() {
        const stream = () => this.stores.streaming?.getCurrentUserActiveStream();
        const active = stream();
        if (!active) return this.announce("Keine Übertragung aktiv");
        const { streamType, guildId, channelId, ownerId } = active;
        const streamKey = [streamType, guildId, channelId, ownerId].filter(Boolean).join(":");
        if (this.streamActions?.stopStream) this.streamActions.stopStream(streamKey);
        else this.dispatcher.dispatch({ type: "STREAM_STOP", streamKey });
        this.verify(() => !stream(), "Übertragung beendet", "Übertragung nicht beendbar");
    }

    verify(check, success, failure) {
        const timer = setTimeout(() => {
            this.timers.delete(timer);
            this.announce(check() ? success : failure);
            this.sendState();
        }, 1500);
        this.timers.add(timer);
    }

    joinFavorite(slot) {
        const id = this.favorites[slot];
        if (!id) return this.announce(`Platz ${slot} ist frei`);
        const channel = this.stores.channel.getChannel(id);
        if (!channel) return this.announce(`Platz ${slot}: Channel nicht gefunden`);
        if (this.stores.selected.getVoiceChannelId() === id) return;
        this.voice.selectVoiceChannel(id);
        this.announce(`${channel.name} betreten`);
    }

    answer(accept) {
        const me = this.stores.user.getCurrentUser().id;
        const call = this.stores.call.getCalls().find(c => c.ringing?.includes(me));
        if (!call) return this.announce("Kein eingehender Anruf");
        if (accept) this.voice.selectVoiceChannel(call.channelId);
        else this.ringing.stopRinging(call.channelId);
        this.announce(accept ? "Anruf angenommen" : "Anruf abgelehnt");
    }

    // ---- Favoriten ----

    addMenu(tree, props) {
        const channel = props?.channel;
        if (!channel || !VOICE_TYPES.includes(channel.type)) return;
        const { ContextMenu } = BdApi;
        const items = SLOTS.map(slot => ({
            type: "text",
            id: `vrcb-fav-${slot}`,
            label: `Als VRChat-Favorit ${slot} setzen${this.favorites[slot] ? ` (ersetzt ${this.channelName(this.favorites[slot])})` : ""}`,
            action: () => this.setFavorite(slot, channel.id)
        }));
        const menu = ContextMenu.buildItem({ type: "submenu", id: "vrcb-fav", label: "VRChat-Favorit", items });
        const children = tree?.props?.children;
        if (Array.isArray(children)) children.push(ContextMenu.buildItem({ type: "separator" }), menu);
    }

    setFavorite(slot, id) {
        if (!this.connected) return BdApi.UI.showToast("VRChat-Brücke läuft nicht, Änderung nicht möglich", { type: "error" });
        this.send({ type: "setFavorite", slot: String(slot), id: id ?? null });
        this.note(id ? `Platz ${slot}: ${this.channelName(id)}` : `Platz ${slot} geleert`);
    }

    channelName(id) {
        return this.stores.channel.getChannel(id)?.name ?? "unbekannt";
    }

    // ---- Anzeige ----

    note(text) {
        this.log.unshift(`${new Date().toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" })} ${text}`);
        this.log.length = Math.min(this.log.length, 8);
        this.render();
    }

    announce(text) {
        this.note(text);
        this.send({ type: "result", text });
        if (!this.toasts) return;
        this.toastNode?.remove();
        this.toastNode = this.element("div", "vrcb-toast", `VR › ${text}`);
        document.body.append(this.toastNode);
        clearTimeout(this.toastTimer);
        this.toastTimer = setTimeout(() => this.toastNode?.remove(), 2500);
    }

    element(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined) node.textContent = text;
        return node;
    }

    getSettingsPanel() {
        this.panel = this.element("div", "vrcb");
        this.render();
        return this.panel;
    }

    render() {
        if (!this.panel) return;
        const el = (...args) => this.element(...args);
        const box = (title, value, ok) => {
            const node = el("div", "vrcb-box", title);
            node.append(el("div", ok ? "vrcb-ok" : "vrcb-warn", value));
            return node;
        };
        const button = (text, action) => {
            const node = el("button", "", text);
            node.onclick = action;
            return node;
        };

        const muted = this.stores.media.isSelfMute() || this.stores.media.isSelfDeaf();
        const status = el("div", "vrcb-grid");
        status.append(
            box("Brücke", this.connected ? "verbunden" : "getrennt", this.connected),
            box("VRChat", this.vrchat ? "verbunden" : "nicht gefunden", this.vrchat),
            box("Mikro", muted ? "stumm" : "an", !muted)
        );

        const favorites = SLOTS.map(slot => {
            const id = this.favorites[slot];
            const guildId = id && this.stores.channel.getChannel(id)?.guild_id;
            const guild = guildId ? this.stores.guild.getGuild(guildId)?.name : "";
            const row = el("div", "vrcb-row");
            row.append(el("span", id ? "" : "vrcb-dim", `[${slot}] ${id ? this.channelName(id) : "frei"}${guild ? ` · ${guild}` : ""}`));
            if (id) row.append(button("Entfernen", () => this.setFavorite(slot, null)));
            return row;
        });

        const toastRow = el("div", "vrcb-row");
        toastRow.append(el("span", "", "Einblendungen"), button(this.toasts ? "An" : "Aus", () => {
            if (!this.connected) return BdApi.UI.showToast("VRChat-Brücke läuft nicht, Änderung nicht möglich", { type: "error" });
            this.send({ type: "setToasts", value: !this.toasts });
        }));

        const log = el("div", "vrcb-dim");
        log.style.marginTop = "10px";
        log.append(...this.log.map(line => el("div", "", line)));

        this.panel.replaceChildren(status, ...favorites, toastRow, log);
    }
};
