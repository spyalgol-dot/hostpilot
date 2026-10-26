package dev.playstix.hostpilot.link;

import com.google.gson.Gson;
import com.google.gson.JsonElement;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.mojang.serialization.JsonOps;
import net.minecraft.core.RegistryAccess;
import net.minecraft.core.component.DataComponents;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.nbt.CompoundTag;
import net.minecraft.nbt.NbtOps;
import net.minecraft.nbt.Tag;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.enchantment.Enchantment;

/** Items to and from JSON. "raw" is the game's own item codec, so names, enchants and shulker contents round-trip exactly. */
final class Json {
	static final Gson GSON = new Gson();

	private Json() {}

	static RegistryAccess registries() {
		return Link.server.registryAccess();
	}

	static JsonElement raw(ItemStack s) {
		return ItemStack.CODEC.encodeStart(registries().createSerializationContext(JsonOps.INSTANCE), s).getOrThrow();
	}

	static ItemStack fromRaw(JsonElement raw) {
		if (raw == null || raw.isJsonNull()) return ItemStack.EMPTY;
		return ItemStack.CODEC.parse(registries().createSerializationContext(JsonOps.INSTANCE), raw)
			.getOrThrow(msg -> new IllegalArgumentException("Bad item: " + msg));
	}

	static ItemStack fromNbt(Tag tag) {
		return ItemStack.CODEC.parse(registries().createSerializationContext(NbtOps.INSTANCE), tag)
			.result().orElse(ItemStack.EMPTY);
	}

	static CompoundTag toNbt(ItemStack s) {
		return (CompoundTag) ItemStack.CODEC.encodeStart(registries().createSerializationContext(NbtOps.INSTANCE), s).getOrThrow();
	}

	/** What the panel shows (name, enchants, durability) plus the raw item for moving it around. */
	static JsonElement view(ItemStack s) {
		if (s.isEmpty()) return JsonNull.INSTANCE;
		var o = new JsonObject();
		o.addProperty("id", BuiltInRegistries.ITEM.getKey(s.getItem()).toString());
		o.addProperty("count", s.getCount());
		o.addProperty("name", s.getHoverName().getString());
		o.addProperty("custom", s.has(DataComponents.CUSTOM_NAME));
		o.addProperty("max", s.getOrDefault(DataComponents.MAX_STACK_SIZE, 1));
		if (s.isDamageableItem()) {
			o.addProperty("damage", s.getDamageValue());
			o.addProperty("maxDamage", s.getMaxDamage());
		}
		var ench = new com.google.gson.JsonArray();
		for (var e : s.getEnchantments().entrySet())
			ench.add(Enchantment.getFullname(e.getKey(), e.getIntValue()).getString());
		if (!ench.isEmpty()) o.add("enchants", ench);
		var box = s.get(DataComponents.CONTAINER);
		if (box != null) o.addProperty("holds", box.nonEmptyItemCopyStream().count());
		o.add("raw", raw(s));
		return o;
	}
}
