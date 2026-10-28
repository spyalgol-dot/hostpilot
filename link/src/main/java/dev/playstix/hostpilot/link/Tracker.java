package dev.playstix.hostpilot.link;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.dedicated.DedicatedServer;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.stats.Stats;
import net.minecraft.world.item.ItemStack;

/**
 * Streams what changed: players every second, inventory slots every half second, stats every 5 seconds.
 * Performance goes out every 5 seconds from the link thread instead (see {@link #sendPerf}).
 */
final class Tracker {
	private static final Map<UUID, ItemStack[]> lastInv = new HashMap<>();
	private static final Map<UUID, ItemStack[]> lastEnder = new HashMap<>();
	private static String lastPlayers = "";
	private static int tick;
	private static volatile long lastTickNanos = System.nanoTime();
	private static volatile long ticksDone; // written by the server thread only
	private static long perfTicks, perfNanos = System.nanoTime(); // link thread only

	private Tracker() {}

	static void tick(MinecraftServer s) {
		lastTickNanos = System.nanoTime();
		ticksDone++;
		var w = Link.wire;
		if (w == null || !w.connected()) return;
		tick++;
		var players = s.getPlayerList().getPlayers();
		if (tick % 10 == 0) for (var p : players) sendInventory(p);
		if (tick % 20 == 0) sendPlayers(players);
		if (tick % 100 == 0) for (var p : players) sendStats(p);
	}

	/** After a reconnect: send everything again. */
	static void resendAll() {
		lastInv.clear();
		lastEnder.clear();
		lastPlayers = "";
	}

	static void forget(ServerPlayer p) {
		lastInv.remove(p.getUUID());
		lastEnder.remove(p.getUUID());
	}

	private static void sendInventory(ServerPlayer p) {
		var id = p.getUUID();
		var full = !lastInv.containsKey(id);
		var inv = diff(lastInv.computeIfAbsent(id, k -> new ItemStack[PlayerData.INV]), p, false, full);
		var ender = diff(lastEnder.computeIfAbsent(id, k -> new ItemStack[PlayerData.ENDER]), p, true, full);
		if (!full && inv.isEmpty() && ender.isEmpty()) return;
		var m = new JsonObject();
		m.addProperty("t", "inv");
		m.addProperty("uuid", id.toString());
		m.addProperty("full", full);
		m.add("inv", inv);
		m.add("ender", ender);
		Link.send(m);
	}

	private static JsonObject diff(ItemStack[] last, ServerPlayer p, boolean ender, boolean full) {
		var out = new JsonObject();
		for (var i = 0; i < last.length; i++) {
			var cur = ender ? p.getEnderChestInventory().getItem(i) : p.getInventory().getItem(i);
			if (!full && last[i] != null && ItemStack.matches(cur, last[i])) continue;
			last[i] = cur.copy();
			if (!full || !cur.isEmpty()) out.add(Integer.toString(i), Json.view(cur));
		}
		return out;
	}

	static JsonObject fullInventory(ServerPlayer p) {
		return new PlayerData.Online(p).toJson();
	}

	private static void sendPlayers(java.util.List<ServerPlayer> players) {
		var arr = new JsonArray();
		for (var p : players) arr.add(player(p));
		var text = arr.toString();
		if (text.equals(lastPlayers)) return;
		lastPlayers = text;
		var m = new JsonObject();
		m.addProperty("t", "players");
		m.add("players", arr);
		Link.send(m);
	}

	static JsonObject player(ServerPlayer p) {
		var o = new JsonObject();
		o.addProperty("uuid", p.getUUID().toString());
		o.addProperty("name", p.getGameProfile().name());
		o.addProperty("x", round(p.getX()));
		o.addProperty("y", round(p.getY()));
		o.addProperty("z", round(p.getZ()));
		o.addProperty("dim", p.level().dimension().identifier().toString());
		o.addProperty("health", round(p.getHealth()));
		o.addProperty("maxHealth", round(p.getMaxHealth()));
		o.addProperty("food", p.getFoodData().getFoodLevel());
		o.addProperty("saturation", round(p.getFoodData().getSaturationLevel()));
		o.addProperty("xpLevel", p.experienceLevel);
		o.addProperty("xpProgress", round(p.experienceProgress));
		o.addProperty("gamemode", p.gameMode().getName());
		o.addProperty("ping", p.connection.latency());
		o.addProperty("ip", p.getIpAddress());
		var effects = new JsonArray();
		for (var e : p.getActiveEffects()) effects.add(e.getEffect().value().getDisplayName().getString());
		o.add("effects", effects);
		return o;
	}

	private static void sendStats(ServerPlayer p) {
		var st = p.getStats();
		var m = new JsonObject();
		m.addProperty("t", "stats");
		m.addProperty("uuid", p.getUUID().toString());
		var o = new JsonObject();
		o.addProperty("playTime", st.getValue(Stats.CUSTOM.get(Stats.PLAY_TIME)));
		o.addProperty("deaths", st.getValue(Stats.CUSTOM.get(Stats.DEATHS)));
		o.addProperty("mobKills", st.getValue(Stats.CUSTOM.get(Stats.MOB_KILLS)));
		o.addProperty("playerKills", st.getValue(Stats.CUSTOM.get(Stats.PLAYER_KILLS)));
		o.addProperty("jumps", st.getValue(Stats.CUSTOM.get(Stats.JUMP)));
		long cm = 0;
		for (var stat : new net.minecraft.resources.Identifier[] {Stats.WALK_ONE_CM, Stats.SPRINT_ONE_CM, Stats.SWIM_ONE_CM, Stats.FLY_ONE_CM, Stats.AVIATE_ONE_CM})
			cm += st.getValue(Stats.CUSTOM.get(stat));
		o.addProperty("distanceCm", cm);
		long mined = 0;
		for (var stat : Stats.BLOCK_MINED) mined += st.getValue(stat);
		o.addProperty("blocksMined", mined);
		m.add("stats", o);
		Link.send(m);
	}

	/**
	 * Runs on the link thread, not the server thread, so it still reports when ticks stop: the empty-server
	 * pause skips the end-of-tick event entirely, and a stuck tick is exactly when the app most needs to know.
	 * Reads a few fields without locking; a value one tick stale is fine for a 5-second display.
	 * The target and the /tick states let the app tell lag from rate changes someone made on purpose.
	 */
	static void sendPerf(MinecraftServer s) {
		var rates = s.tickRateManager();
		var target = rates.tickrate();
		var mspt = s.getAverageTickTimeNanos() / 1_000_000.0;
		var sinceTickMs = (System.nanoTime() - lastTickNanos) / 1_000_000;
		var pauseWhenEmpty = s instanceof DedicatedServer d && d.pauseWhenEmptySeconds() > 0;
		var paused = sinceTickMs > 2000 && pauseWhenEmpty && s.getPlayerCount() == 0;
		var stalled = sinceTickMs > 2000 && !paused;
		var sprinting = rates.isSprinting();
		// Ticks that really ran since the last report: right when lagging, sprinting, paused or stuck alike.
		var now = System.nanoTime();
		var done = ticksDone;
		var rate = (done - perfTicks) * 1e9 / Math.max(1, now - perfNanos);
		perfTicks = done;
		perfNanos = now;
		var tps = sprinting ? rate : Math.min(target, rate); // timer jitter can read a hair over the target
		var m = new JsonObject();
		m.addProperty("t", "perf");
		m.addProperty("mspt", round(mspt));
		m.addProperty("tps", round(tps));
		m.addProperty("target", round(target));
		m.addProperty("frozen", rates.isFrozen());
		m.addProperty("sprinting", sprinting);
		m.addProperty("stepping", rates.isSteppingForward());
		m.addProperty("paused", paused);
		if (stalled) m.addProperty("stalledMs", sinceTickMs);
		Link.send(m);
	}

	private static double round(double v) {
		return Math.round(v * 10) / 10.0;
	}
}
