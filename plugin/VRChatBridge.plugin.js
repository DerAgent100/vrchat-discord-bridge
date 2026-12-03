/**
 * @name VRChatBridge
 * @author DerAgent100
 * @description Steuert Mute, Deafen, Voice-Channels und Anrufe aus VRChat (braucht die VRChatBridge-Brücke).
 * @version 1.0.0
 * @source https://github.com/DerAgent100/vrchat-discord-bridge
 */

const NAME = "VRChatBridge";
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
            user: Webpack.getStore("UserStore")
        };
        this.audio = Webpack.getByKeys("toggleSelfMute", "toggleSelfDeaf");
        this.dispatcher = Webpack.getByKeys("dispatch", "subscribe");
        this.voice = Webpack.getByKeys("selectVoiceChannel", "selectChannel");
        this.ringing = Webpack.getByKeys("ring", "stopRinging");

        this.favorites = BdApi.Data.load(NAME, "favorites") || {};
        this.toasts = BdApi.Data.load(NAME, "toasts") ?? true;
        this.log = [];
        this.vrchat = false;
        this.running = true;

        BdApi.DOM.addStyle(NAME, CSS);
        this.onMedia = () => this.sendState();
        this.stores.media.addChangeListener(this.onMedia);
        this.unpatch = BdApi.ContextMenu.patch("channel-context", (tree, props) => this.addMenu(tree, props));
        this.connect();
    }

    stop() {
        this.running = false;
        clearTimeout(this.retry);
        clearTimeout(this.toastTimer);
        this.socket?.close();
        this.stores.media.removeChangeListener(this.onMedia);
        this.unpatch?.();
        this.toastNode?.remove();
        BdApi.DOM.removeStyle(NAME);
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
            this.sendState();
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
        const state = { type: "state", mute: this.stores.media.isSelfMute(), deafen: this.stores.media.isSelfDeaf() };
        const text = JSON.stringify(state);
        if (text !== this.lastState) {
            this.lastState = text;
            this.socket.send(text);
        }
        this.render();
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
        if (id) this.favorites[slot] = id;
        else delete this.favorites[slot];
        BdApi.Data.save(NAME, "favorites", this.favorites);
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
            this.toasts = !this.toasts;
            BdApi.Data.save(NAME, "toasts", this.toasts);
            this.render();
        }));

        const log = el("div", "vrcb-dim");
        log.style.marginTop = "10px";
        log.append(...this.log.map(line => el("div", "", line)));

        this.panel.replaceChildren(status, ...favorites, toastRow, log);
    }
};
