package dev.playstix.hostpilot.link;

import com.google.gson.JsonObject;
import net.fabricmc.api.DedicatedServerModInitializer;
import net.fabricmc.fabric.api.command.v2.CommandRegistrationCallback;
import net.fabricmc.fabric.api.entity.event.v1.ServerLivingEntityEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerLifecycleEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerTickEvents;
import net.fabricmc.fabric.api.message.v1.ServerMessageEvents;
import net.fabricmc.fabric.api.networking.v1.ServerPlayConnectionEvents;
import net.fabricmc.loader.api.FabricLoader;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerPlayer;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

/**
 * HostPilot Link: connects OUT to the HostPilot app (config/hostpilot-link.json, written by the app
 * before every start) and streams players, inventories, ender chests, stats and TPS; the app sends
 * back edits. Without that config file the mod does nothing except the owner commands.
 */
public final class Link implements DedicatedServerModInitializer {
	public static final Logger LOG = LoggerFactory.getLogger("hostpilot-link");
	public static final String VERSION = "1.2.0";

	static MinecraftServer server;
	static Wire wire;
	static volatile Settings settings = new Settings();

	@Override
	public void onInitializeServer() {
		ServerLifecycleEvents.SERVER_STARTED.register(s -> {
			server = s;
			settings = Settings.read(FabricLoader.getInstance().getConfigDir().resolve("hostpilot-link.json"));
			if (settings.url == null) {
				LOG.info("No HostPilot config found; the app connection is off.");
				return;
			}
			wire = new Wire(settings.url, msg -> s.execute(() -> Requests.handle(msg)));
			wire.start();
			wire.every(5, () -> Tracker.sendPerf(s));
		});
		ServerLifecycleEvents.SERVER_STOPPING.register(s -> {
			if (wire != null) wire.close();
		});
		ServerTickEvents.END_SERVER_TICK.register(Tracker::tick);
		ServerPlayConnectionEvents.JOIN.register((handler, sender, s) -> event("join", handler.player, null));
		ServerPlayConnectionEvents.DISCONNECT.register((handler, s) -> {
			event("leave", handler.player, null);
			Tracker.forget(handler.player);
		});
		// Before the items drop: the app keeps this as a "what they had when they died" snapshot.
		ServerLivingEntityEvents.ALLOW_DEATH.register((entity, source, amount) -> {
			if (entity instanceof ServerPlayer p) {
				var e = eventJson("death", p, source.getLocalizedDeathMessage(p).getString());
				var by = source.getEntity();
				if (by instanceof ServerPlayer killer) e.addProperty("killer", killer.getGameProfile().name());
				else if (by != null) e.addProperty("mob", by.getName().getString());
				e.add("inv", Tracker.fullInventory(p));
				send(e);
			}
			return true;
		});
		// "!home"-style commands that HostPilot (scripts or built-ins) answers go to the app instead of into chat.
		ServerMessageEvents.ALLOW_CHAT_MESSAGE.register((message, sender, params) -> {
			var text = message.signedContent();
			if (!text.startsWith("!") || wire == null || !wire.connected()) return true;
			var name = text.substring(1).split("\\s+", 2)[0].toLowerCase(java.util.Locale.ROOT);
			if (!settings.aliases.contains(name)) return true;
			event("alias", sender, text);
			return false;
		});
		ServerMessageEvents.CHAT_MESSAGE.register((message, sender, params) ->
			event("chat", sender, message.signedContent()));
		CommandRegistrationCallback.EVENT.register((dispatcher, context, env) -> OwnerCommands.register(dispatcher));
	}

	static void send(JsonObject msg) {
		var w = wire;
		if (w != null) w.send(msg);
	}

	static void reply(long id, Object data, String error) {
		var r = new JsonObject();
		r.addProperty("t", "reply");
		r.addProperty("id", id);
		r.addProperty("ok", error == null);
		if (error != null) r.addProperty("error", error);
		if (data != null) r.add("data", Json.GSON.toJsonTree(data));
		send(r);
	}

	static JsonObject eventJson(String kind, ServerPlayer p, String text) {
		var e = new JsonObject();
		e.addProperty("t", "event");
		e.addProperty("kind", kind);
		e.addProperty("uuid", p.getUUID().toString());
		e.addProperty("name", p.getGameProfile().name());
		if (text != null) e.addProperty("text", text);
		return e;
	}

	static void event(String kind, ServerPlayer p, String text) {
		send(eventJson(kind, p, text));
	}

	/** Called by Wire when the app connection (re)opens. */
	static void onConnected() {
		var hello = new JsonObject();
		hello.addProperty("t", "hello");
		hello.addProperty("link", VERSION);
		hello.addProperty("mc", net.minecraft.SharedConstants.getCurrentVersion().name());
		send(hello);
		var s = server;
		if (s != null) s.execute(Tracker::resendAll);
	}
}
