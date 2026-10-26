package dev.playstix.hostpilot.link;

import com.google.gson.JsonObject;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.Arrays;
import java.util.UUID;
import net.minecraft.nbt.CompoundTag;
import net.minecraft.nbt.ListTag;
import net.minecraft.nbt.NbtIo;
import net.minecraft.nbt.NbtUtils;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.players.NameAndId;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.level.storage.LevelResource;

/**
 * A player's inventory and ender chest, live when they're online and from their save file when not.
 * Inventory slots: 0-8 hotbar, 9-35 main, 36 feet, 37 legs, 38 chest, 39 head, 40 offhand (the game's own numbering).
 * Everything runs on the server thread, so a player can't log in halfway through an offline edit.
 */
abstract sealed class PlayerData {
	static final int INV = 41, ENDER = 27;
	private static final String[] EQUIPMENT = {"feet", "legs", "chest", "head", "offhand"};

	abstract ItemStack get(boolean ender, int slot);

	abstract void set(boolean ender, int slot, ItemStack stack);

	abstract boolean online();

	/** Writes offline changes to disk; nothing to do for online players. */
	void save() throws IOException {}

	static PlayerData of(MinecraftServer server, UUID id) throws IOException {
		var p = server.getPlayerList().getPlayer(id);
		return p != null ? new Online(p) : Offline.load(server, id);
	}

	static void checkSlot(boolean ender, int slot) {
		if (slot < 0 || slot >= (ender ? ENDER : INV)) throw new IllegalArgumentException("No such slot: " + slot);
	}

	JsonObject toJson() {
		var o = new JsonObject();
		o.addProperty("online", online());
		o.add("inv", slots(false));
		o.add("ender", slots(true));
		return o;
	}

	JsonObject slots(boolean ender) {
		var o = new JsonObject();
		for (var i = 0; i < (ender ? ENDER : INV); i++) {
			var s = get(ender, i);
			if (!s.isEmpty()) o.add(Integer.toString(i), Json.view(s));
		}
		return o;
	}

	static final class Online extends PlayerData {
		final ServerPlayer player;

		Online(ServerPlayer player) {
			this.player = player;
		}

		@Override
		ItemStack get(boolean ender, int slot) {
			checkSlot(ender, slot);
			return ender ? player.getEnderChestInventory().getItem(slot) : player.getInventory().getItem(slot);
		}

		@Override
		void set(boolean ender, int slot, ItemStack stack) {
			checkSlot(ender, slot);
			if (ender) player.getEnderChestInventory().setItem(slot, stack);
			else player.getInventory().setItem(slot, stack);
		}

		@Override
		boolean online() {
			return true;
		}
	}

	static final class Offline extends PlayerData {
		final MinecraftServer server;
		final UUID id;
		final CompoundTag tag;
		final ItemStack[] inv = new ItemStack[INV];
		final ItemStack[] ender = new ItemStack[ENDER];

		Offline(MinecraftServer server, UUID id, CompoundTag tag) {
			this.server = server;
			this.id = id;
			this.tag = tag;
			Arrays.fill(inv, ItemStack.EMPTY);
			Arrays.fill(ender, ItemStack.EMPTY);
			for (var t : tag.getListOrEmpty("Inventory").compoundStream().toList()) {
				int slot = t.getByteOr("Slot", (byte) -1);
				if (slot >= 0 && slot < 36) inv[slot] = Json.fromNbt(t);
			}
			var eq = tag.getCompoundOrEmpty("equipment");
			for (var i = 0; i < EQUIPMENT.length; i++) {
				var item = eq.getCompound(EQUIPMENT[i]);
				if (item.isPresent()) inv[36 + i] = Json.fromNbt(item.get());
			}
			for (var t : tag.getListOrEmpty("EnderItems").compoundStream().toList()) {
				int slot = t.getByteOr("Slot", (byte) -1);
				if (slot >= 0 && slot < ENDER) ender[slot] = Json.fromNbt(t);
			}
		}

		static Offline load(MinecraftServer server, UUID id) {
			// loadPlayerData runs the game's data fixer, so older saves come back in today's format.
			var tag = server.getPlayerList().loadPlayerData(new NameAndId(id, ""))
				.orElseThrow(() -> new IllegalArgumentException("That player has never joined this world."));
			return new Offline(server, id, tag);
		}

		@Override
		ItemStack get(boolean ender, int slot) {
			checkSlot(ender, slot);
			return ender ? this.ender[slot] : inv[slot];
		}

		@Override
		void set(boolean ender, int slot, ItemStack stack) {
			checkSlot(ender, slot);
			if (ender) this.ender[slot] = stack;
			else inv[slot] = stack;
		}

		@Override
		boolean online() {
			return false;
		}

		@Override
		void save() throws IOException {
			if (server.getPlayerList().getPlayer(id) != null)
				throw new IllegalStateException("They just came online; edit them live instead.");
			var list = new ListTag();
			for (var i = 0; i < 36; i++) {
				if (inv[i].isEmpty()) continue;
				var t = Json.toNbt(inv[i]);
				t.putByte("Slot", (byte) i);
				list.add(t);
			}
			tag.put("Inventory", list);
			var eq = tag.getCompoundOrEmpty("equipment").copy(); // keeps body/saddle slots we don't edit
			for (var i = 0; i < EQUIPMENT.length; i++) {
				if (inv[36 + i].isEmpty()) eq.remove(EQUIPMENT[i]);
				else eq.put(EQUIPMENT[i], Json.toNbt(inv[36 + i]));
			}
			if (eq.isEmpty()) tag.remove("equipment");
			else tag.put("equipment", eq);
			var enderList = new ListTag();
			for (var i = 0; i < ENDER; i++) {
				if (ender[i].isEmpty()) continue;
				var t = Json.toNbt(ender[i]);
				t.putByte("Slot", (byte) i);
				enderList.add(t);
			}
			tag.put("EnderItems", enderList);
			NbtUtils.addCurrentDataVersion(tag);

			// Same dance as the game: temp file, keep the previous as .dat_old, then swap in.
			var dir = server.getWorldPath(LevelResource.PLAYER_DATA_DIR);
			Files.createDirectories(dir);
			var file = dir.resolve(id + ".dat");
			var tmp = Files.createTempFile(dir, id + "-", ".dat");
			NbtIo.writeCompressed(tag, tmp);
			if (Files.exists(file)) Files.copy(file, dir.resolve(id + ".dat_old"), StandardCopyOption.REPLACE_EXISTING);
			Files.move(tmp, file, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
		}
	}
}
