package dev.playstix.hostpilot.link;

import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.util.ArrayList;
import java.util.UUID;
import net.fabricmc.fabric.api.gametest.v1.GameTest;
import net.minecraft.core.component.DataComponents;
import net.minecraft.core.registries.Registries;
import net.minecraft.gametest.framework.GameTestHelper;
import net.minecraft.nbt.CompoundTag;
import net.minecraft.network.chat.Component;
import net.minecraft.server.players.NameAndId;
import net.minecraft.world.entity.EquipmentSlot;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.item.component.ItemContainerContents;
import net.minecraft.world.item.enchantment.Enchantments;

/** ./gradlew runGameTest — checks the parts that would lose items if they were wrong. */
public final class LinkGameTest {
	/** An enchanted, named, damaged sword. */
	private static ItemStack sword(GameTestHelper h) {
		var s = new ItemStack(Items.DIAMOND_SWORD);
		s.set(DataComponents.CUSTOM_NAME, Component.literal("Excalibur"));
		s.enchant(h.getLevel().registryAccess().lookupOrThrow(Registries.ENCHANTMENT).getOrThrow(Enchantments.SHARPNESS), 5);
		s.setDamageValue(42);
		return s;
	}

	/** A shulker box holding 27 different stacks, one of them the sword. */
	private static ItemStack shulker(GameTestHelper h) {
		var items = new ArrayList<ItemStack>();
		items.add(sword(h));
		for (var i = 1; i < 27; i++) items.add(new ItemStack(Items.COBBLESTONE, i));
		var box = new ItemStack(Items.SHULKER_BOX);
		box.set(DataComponents.CONTAINER, ItemContainerContents.fromItems(items));
		return box;
	}

	private static void same(GameTestHelper h, ItemStack want, ItemStack got, String what) {
		h.assertTrue(ItemStack.matches(want, got), Component.literal(what + ": expected " + want + " got " + got));
	}

	@GameTest
	public void itemsRoundTripThroughJsonAndNbt(GameTestHelper h) {
		for (var s : new ItemStack[] {sword(h), shulker(h), new ItemStack(Items.COBBLESTONE, 64)}) {
			same(h, s, Json.fromRaw(Json.raw(s)), "json");
			same(h, s, Json.fromNbt(Json.toNbt(s)), "nbt");
		}
		var view = Json.view(sword(h)).getAsJsonObject();
		h.assertTrue(view.get("name").getAsString().equals("Excalibur"), Component.literal("name"));
		h.assertTrue(view.get("maxDamage").getAsInt() == 1561 && view.get("damage").getAsInt() == 42, Component.literal("durability"));
		h.assertTrue(view.getAsJsonArray("enchants").size() == 1, Component.literal("enchants"));
		h.assertTrue(Json.view(shulker(h)).getAsJsonObject().get("holds").getAsInt() == 27, Component.literal("holds"));
		h.succeed();
	}

	@GameTest
	public void editsAnOnlinePlayer(GameTestHelper h) {
		var p = h.makeMockServerPlayerInLevel();
		var data = new PlayerData.Online(p);
		data.set(true, 5, shulker(h));
		data.set(false, 39, new ItemStack(Items.DIAMOND_HELMET));
		data.set(false, 40, sword(h));
		same(h, shulker(h), p.getEnderChestInventory().getItem(5), "ender slot 5");
		same(h, new ItemStack(Items.DIAMOND_HELMET), p.getItemBySlot(EquipmentSlot.HEAD), "head");
		same(h, sword(h), p.getItemBySlot(EquipmentSlot.OFFHAND), "offhand");

		// /invsee layout: chest slot 36 is the helmet, 27 is hotbar slot 0
		p.getInventory().setItem(0, new ItemStack(Items.COBBLESTONE, 3));
		var view = new OwnerCommands.DataContainer(data, false, invLayout());
		same(h, new ItemStack(Items.DIAMOND_HELMET), view.getItem(36), "chest view head");
		same(h, new ItemStack(Items.COBBLESTONE, 3), view.getItem(27), "chest view hotbar");
		var taken = view.removeItem(27, 2);
		h.assertTrue(taken.getCount() == 2 && p.getInventory().getItem(0).getCount() == 1, Component.literal("take from live inventory"));
		h.assertTrue(view.removeItem(41, 1).isEmpty(), Component.literal("locked filler"));
		h.succeed();
	}

	@GameTest
	public void tellsStackSizesAndUse(GameTestHelper h) throws Exception {
		var sizes = Requests.sizes();
		var sword = sizes.getAsJsonArray("minecraft:diamond_sword");
		h.assertTrue(sword.get(0).getAsInt() == 1 && sword.get(1).getAsInt() == new ItemStack(Items.DIAMOND_SWORD).getMaxDamage(), Component.literal("a sword is alone and wears out"));
		var pearl = sizes.getAsJsonArray("minecraft:ender_pearl");
		h.assertTrue(pearl.get(0).getAsInt() == 16 && pearl.get(1).getAsInt() == 0, Component.literal("sixteen pearls"));
		h.assertTrue(!sizes.has("minecraft:stone"), Component.literal("the usual 64 isn't said"));
		h.succeed();
	}

	@GameTest
	public void offlineSaveThenLoadKeepsEverything(GameTestHelper h) {
		var server = h.getLevel().getServer();
		var id = UUID.randomUUID();
		var data = new PlayerData.Offline(server, id, new CompoundTag());
		data.set(false, 0, sword(h));
		data.set(false, 38, new ItemStack(Items.DIAMOND_HELMET)); // chest slot, odd on purpose
		data.set(true, 26, shulker(h));
		try {
			data.save();
		} catch (Exception e) {
			h.fail("save failed: " + e);
			return;
		}
		var back = PlayerData.Offline.load(server, id);
		same(h, sword(h), back.get(false, 0), "slot 0");
		same(h, new ItemStack(Items.DIAMOND_HELMET), back.get(false, 38), "slot 38");
		same(h, shulker(h), back.get(true, 26), "ender 26");
		h.assertTrue(back.get(false, 1).isEmpty(), Component.literal("slot 1 stays empty"));
		h.succeed();
	}

	@GameTest
	public void guardRules(GameTestHelper h) throws Exception {
		h.assertTrue(Guard.isTailscale(InetAddress.getByName("100.64.0.10")), Component.literal("tailscale ip"));
		h.assertTrue(!Guard.isTailscale(InetAddress.getByName("100.128.0.1")), Component.literal("outside 100.64/10"));
		h.assertTrue(!Guard.isTailscale(InetAddress.getByName("192.168.1.20")), Component.literal("lan"));
		h.assertTrue(Guard.isTailscale(InetAddress.getByName("fd7a:115c:a1e0::10")), Component.literal("tailscale v6"));

		var saved = Link.settings;
		try {
			var s = new Settings();
			s.tailscaleOnly = true;
			s.peers.put("100.70.1.2", "alex@github");
			s.peers.put("100.70.1.3", "sam@github");
			s.nameLocks.put("steve", "alex@github");
			Link.settings = s;
			var steve = new NameAndId(UUID.randomUUID(), "Steve");
			h.assertTrue(Guard.check(new InetSocketAddress("100.70.1.2", 5555), steve) == null, Component.literal("right person"));
			h.assertTrue(Guard.check(new InetSocketAddress("100.70.1.3", 5555), steve) != null, Component.literal("impersonator kicked"));
			h.assertTrue(Guard.check(new InetSocketAddress("8.8.8.8", 5555), new NameAndId(UUID.randomUUID(), "Bob")) != null, Component.literal("internet refused"));
			Guard.editing.add(steve.id());
			h.assertTrue(Guard.check(new InetSocketAddress("100.70.1.2", 5555), steve) != null, Component.literal("locked while edited"));
		} finally {
			Guard.editing.clear();
			Link.settings = saved;
		}
		h.succeed();
	}

	private static int[] invLayout() {
		return OwnerCommands.INV_LAYOUT;
	}
}
