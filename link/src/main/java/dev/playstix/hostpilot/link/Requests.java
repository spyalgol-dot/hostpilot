package dev.playstix.hostpilot.link;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.core.registries.Registries;
import net.minecraft.network.chat.Component;
import net.minecraft.resources.Identifier;
import net.minecraft.resources.ResourceKey;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.level.GameType;

/** Requests from the app ({"id":n,"op":...}); always answered with a reply carrying the same id. Runs on the server thread. */
final class Requests {
	private Requests() {}

	static void handle(JsonObject m) {
		var id = m.has("id") ? m.get("id").getAsLong() : -1;
		try {
			var data = run(m.get("op").getAsString(), m);
			// Suggestions can finish later; never block the server thread waiting for them.
			if (data instanceof CompletableFuture<?> later)
				later.whenComplete((v, e) -> { if (id >= 0) Link.reply(id, v, e == null ? null : e.toString()); });
			else if (id >= 0) Link.reply(id, data, null);
		} catch (Exception e) {
			if (id >= 0) Link.reply(id, null, e.getMessage() != null ? e.getMessage() : e.toString());
			else Link.LOG.warn("Request failed: {}", e.toString());
		}
	}

	/** How many of an item go in one slot and how much use it takes: only where that isn't the usual 64 and none. */
	static JsonObject sizes() {
		var sizes = new JsonObject();
		for (var item : BuiltInRegistries.ITEM) {
			var stack = item.getDefaultInstance();
			int max = stack.getMaxStackSize(), uses = stack.isDamageableItem() ? stack.getMaxDamage() : 0;
			if (max == 64 && uses == 0) continue;
			var a = new JsonArray();
			a.add(max);
			a.add(uses);
			sizes.add(BuiltInRegistries.ITEM.getKey(item).toString(), a);
		}
		return sizes;
	}

	private static Object run(String op, JsonObject m) throws Exception {
		var s = Link.server;
		switch (op) {
			case "settings" -> Link.settings.apply(m.getAsJsonObject("settings"));
			case "inventory" -> {
				return PlayerData.of(s, uuid(m)).toJson();
			}
			case "setSlot" -> {
				var data = PlayerData.of(s, uuid(m));
				data.set(isEnder(m, "where"), m.get("slot").getAsInt(), Json.fromRaw(m.get("item")));
				data.save();
			}
			case "setAll" -> { // restore a snapshot: every slot, in one go
				var data = PlayerData.of(s, uuid(m));
				var inv = m.getAsJsonObject("inv");
				var ender = m.getAsJsonObject("ender");
				for (var i = 0; i < PlayerData.INV; i++)
					data.set(false, i, Json.fromRaw(inv.get(Integer.toString(i))));
				for (var i = 0; i < PlayerData.ENDER; i++)
					data.set(true, i, Json.fromRaw(ender.get(Integer.toString(i))));
				data.save();
			}
			case "move" -> { // drag and drop in the panel: one atomic swap, so nothing is lost or duplicated
				var data = PlayerData.of(s, uuid(m));
				boolean fromEnder = isEnder(m, "fromWhere"), toEnder = isEnder(m, "toWhere");
				int from = m.get("from").getAsInt(), to = m.get("to").getAsInt();
				var a = data.get(fromEnder, from).copy();
				var b = data.get(toEnder, to).copy();
				data.set(toEnder, to, a);
				data.set(fromEnder, from, b);
				data.save();
			}
			case "give" -> {
				var p = online(m);
				var stack = Json.fromRaw(m.get("item"));
				var wanted = stack.getCount();
				if (!p.getInventory().add(stack))
					throw new IllegalStateException("Their inventory is full; gave " + (wanted - stack.getCount()) + " of " + wanted + ".");
			}
			case "tp" -> {
				var p = online(m);
				var level = s.getLevel(ResourceKey.create(Registries.DIMENSION, Identifier.parse(m.get("dim").getAsString())));
				if (level == null) throw new IllegalArgumentException("Unknown dimension.");
				p.teleportTo(level, m.get("x").getAsDouble(), m.get("y").getAsDouble(), m.get("z").getAsDouble(), Set.of(), p.getYRot(), p.getXRot(), true);
			}
			case "tpTo" -> {
				var p = online(m);
				var target = s.getPlayerList().getPlayer(UUID.fromString(m.get("target").getAsString()));
				if (target == null) throw new IllegalArgumentException("They're not online.");
				p.teleportTo(target.level(), target.getX(), target.getY(), target.getZ(), Set.of(), target.getYRot(), target.getXRot(), true);
			}
			case "heal" -> {
				var p = online(m);
				p.setHealth(p.getMaxHealth());
			}
			case "feed" -> {
				var p = online(m);
				p.getFoodData().setFoodLevel(20);
				p.getFoodData().setSaturation(20f);
			}
			case "xp" -> online(m).setExperienceLevels(m.get("level").getAsInt());
			case "gamemode" -> {
				var mode = GameType.byName(m.get("mode").getAsString(), null);
				if (mode == null) throw new IllegalArgumentException("Unknown game mode.");
				online(m).setGameMode(mode);
			}
			case "clearEffects" -> online(m).removeAllEffects();
			case "kick" -> online(m).connection.disconnect(Component.literal(m.has("reason") ? m.get("reason").getAsString() : "Kicked by the server owner."));
			case "items" -> {
				var ids = new JsonArray();
				BuiltInRegistries.ITEM.keySet().stream().map(Identifier::toString).sorted().forEach(ids::add);
				return ids;
			}
			case "sizes" -> {
				return sizes();
			}
			case "describe" -> { // panel's "give" preview: what would this item look like
				return Json.view(Json.fromRaw(m.get("item")));
			}
			case "complete" -> { // console autocomplete: the same suggestions the in-game chat box shows
				var text = m.get("text").getAsString();
				var dispatcher = s.getCommands().getDispatcher();
				var parse = dispatcher.parse(text, s.createCommandSourceStack());
				return dispatcher.getCompletionSuggestions(parse).thenApply(sug -> {
					var arr = new JsonArray();
					for (var x : sug.getList()) {
						if (arr.size() >= 50) break;
						var o = new JsonObject();
						o.addProperty("text", x.getText());
						o.addProperty("start", x.getRange().getStart());
						o.addProperty("end", x.getRange().getEnd());
						arr.add(o);
					}
					return arr;
				});
			}
			default -> throw new IllegalArgumentException("Unknown request: " + op);
		}
		return null;
	}

	private static UUID uuid(JsonObject m) {
		return UUID.fromString(m.get("uuid").getAsString());
	}

	private static boolean isEnder(JsonObject m, String key) {
		return m.has(key) && "ender".equals(m.get(key).getAsString());
	}

	private static ServerPlayer online(JsonObject m) {
		var p = Link.server.getPlayerList().getPlayer(uuid(m));
		if (p == null) throw new IllegalArgumentException("They're not online.");
		return p;
	}
}
