package dev.playstix.hostpilot.link;

import static net.minecraft.commands.Commands.argument;
import static net.minecraft.commands.Commands.literal;

import com.google.gson.JsonParser;
import com.mojang.brigadier.CommandDispatcher;
import com.mojang.brigadier.arguments.StringArgumentType;
import com.mojang.brigadier.context.CommandContext;
import com.mojang.brigadier.suggestion.SuggestionProvider;
import java.nio.file.Files;
import java.util.Optional;
import net.minecraft.ChatFormatting;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.SharedSuggestionProvider;
import net.minecraft.core.component.DataComponents;
import net.minecraft.network.chat.Component;
import net.minecraft.server.players.NameAndId;
import net.minecraft.stats.Stats;
import net.minecraft.world.Container;
import net.minecraft.world.SimpleMenuProvider;
import net.minecraft.world.entity.player.Inventory;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.inventory.ChestMenu;
import net.minecraft.world.inventory.MenuType;
import net.minecraft.world.inventory.Slot;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.level.storage.LevelResource;

/** /invsee, /endersee, /whereis, /pstats: owners only, online or offline targets, plain vanilla chest screens. */
final class OwnerCommands {
	private static final SuggestionProvider<CommandSourceStack> ONLINE =
		(c, b) -> SharedSuggestionProvider.suggest(c.getSource().getServer().getPlayerNames(), b);

	/** Chest slot → inventory slot. Rows 1-3 main inventory, row 4 hotbar, row 5 head/chest/legs/feet/offhand; -1 = locked. */
	static final int[] INV_LAYOUT = new int[45];

	static {
		for (var d = 0; d < 27; d++) INV_LAYOUT[d] = 9 + d;
		for (var d = 27; d < 36; d++) INV_LAYOUT[d] = d - 27;
		int[] gear = {39, 38, 37, 36, 40, -1, -1, -1, -1};
		System.arraycopy(gear, 0, INV_LAYOUT, 36, 9);
	}

	private OwnerCommands() {}

	static void register(CommandDispatcher<CommandSourceStack> d) {
		d.register(literal("invsee").requires(OwnerCommands::isOwner)
			.then(argument("player", StringArgumentType.word()).suggests(ONLINE).executes(c -> open(c, false))));
		d.register(literal("endersee").requires(OwnerCommands::isOwner)
			.then(argument("player", StringArgumentType.word()).suggests(ONLINE).executes(c -> open(c, true))));
		d.register(literal("whereis").requires(OwnerCommands::isOwner)
			.then(argument("player", StringArgumentType.word()).suggests(ONLINE).executes(OwnerCommands::whereis)));
		d.register(literal("pstats").requires(OwnerCommands::isOwner)
			.then(argument("player", StringArgumentType.word()).suggests(ONLINE).executes(OwnerCommands::pstats)));
	}

	private static boolean isOwner(CommandSourceStack src) {
		var p = src.getPlayer();
		return p != null && Guard.isOwner(p);
	}

	private static Optional<NameAndId> find(CommandContext<CommandSourceStack> c) {
		var name = StringArgumentType.getString(c, "player");
		var server = c.getSource().getServer();
		var online = server.getPlayerList().getPlayerByName(name);
		if (online != null) return Optional.of(online.nameAndId());
		return server.services().nameToIdCache().get(name);
	}

	private static int fail(CommandContext<CommandSourceStack> c, String msg) {
		c.getSource().sendFailure(Component.literal(msg));
		return 0;
	}

	private static int open(CommandContext<CommandSourceStack> c, boolean ender) throws com.mojang.brigadier.exceptions.CommandSyntaxException {
		var owner = c.getSource().getPlayerOrException();
		var target = find(c);
		if (target.isEmpty()) return fail(c, "No player by that name has joined this server.");
		var id = target.get();
		PlayerData data;
		try {
			data = PlayerData.of(c.getSource().getServer(), id.id());
		} catch (Exception e) {
			return fail(c, e.getMessage());
		}
		if (!data.online()) Guard.editing.add(id.id());
		var layout = ender ? identity(PlayerData.ENDER) : INV_LAYOUT;
		var view = new DataContainer(data, ender, layout);
		Runnable closed = () -> {
			if (data.online()) return;
			try {
				data.save();
			} catch (Exception e) {
				owner.sendSystemMessage(Component.literal("Couldn't save " + id.name() + ": " + e.getMessage()).withStyle(ChatFormatting.RED));
			} finally {
				Guard.editing.remove(id.id());
			}
		};
		var title = Component.literal(id.name() + (ender ? "'s ender chest" : "'s inventory") + (data.online() ? "" : " (offline)"));
		owner.openMenu(new SimpleMenuProvider((containerId, inv, player) -> menu(containerId, inv, view, ender ? 3 : 5, layout, closed), title));
		return 1;
	}

	private static int[] identity(int n) {
		var a = new int[n];
		for (var i = 0; i < n; i++) a[i] = i;
		return a;
	}

	/** A plain chest screen whose filler slots can't be touched, and which saves offline players when closed. */
	private static ChestMenu menu(int containerId, Inventory inv, Container view, int rows, int[] layout, Runnable closed) {
		var type = rows == 3 ? MenuType.GENERIC_9x3 : MenuType.GENERIC_9x5;
		return new ChestMenu(type, containerId, inv, view, rows) {
			{
				for (var i = 0; i < layout.length; i++) {
					if (layout[i] >= 0) continue;
					var old = slots.get(i);
					var locked = new Slot(view, i, old.x, old.y) {
						@Override
						public boolean mayPlace(ItemStack stack) {
							return false;
						}

						@Override
						public boolean mayPickup(Player player) {
							return false;
						}
					};
					locked.index = i;
					slots.set(i, locked);
				}
			}

			@Override
			public void removed(Player player) {
				super.removed(player);
				closed.run();
			}
		};
	}

	private static int whereis(CommandContext<CommandSourceStack> c) {
		var target = find(c);
		if (target.isEmpty()) return fail(c, "No player by that name has joined this server.");
		var server = c.getSource().getServer();
		var p = server.getPlayerList().getPlayer(target.get().id());
		String text;
		if (p != null) {
			text = String.format("%s is at %d, %d, %d in %s (ping %d ms)", p.getGameProfile().name(),
				p.getBlockX(), p.getBlockY(), p.getBlockZ(), dimName(p.level().dimension().identifier().toString()), p.connection.latency());
		} else {
			var tag = server.getPlayerList().loadPlayerData(target.get());
			if (tag.isEmpty()) return fail(c, "No saved position for that player.");
			var pos = tag.get().getListOrEmpty("Pos");
			text = String.format("%s logged out at %d, %d, %d in %s", target.get().name(),
				(int) Math.floor(pos.getDoubleOr(0, 0)), (int) Math.floor(pos.getDoubleOr(1, 0)), (int) Math.floor(pos.getDoubleOr(2, 0)),
				dimName(tag.get().getStringOr("Dimension", "minecraft:overworld")));
		}
		c.getSource().sendSuccess(() -> Component.literal(text), false);
		return 1;
	}

	private static int pstats(CommandContext<CommandSourceStack> c) {
		var target = find(c);
		if (target.isEmpty()) return fail(c, "No player by that name has joined this server.");
		var server = c.getSource().getServer();
		var p = server.getPlayerList().getPlayer(target.get().id());
		long ticks, deaths, mobs, players;
		if (p != null) {
			var st = p.getStats();
			ticks = st.getValue(Stats.CUSTOM.get(Stats.PLAY_TIME));
			deaths = st.getValue(Stats.CUSTOM.get(Stats.DEATHS));
			mobs = st.getValue(Stats.CUSTOM.get(Stats.MOB_KILLS));
			players = st.getValue(Stats.CUSTOM.get(Stats.PLAYER_KILLS));
		} else {
			try {
				var file = server.getWorldPath(LevelResource.PLAYER_STATS_DIR).resolve(target.get().id() + ".json");
				var custom = JsonParser.parseString(Files.readString(file)).getAsJsonObject()
					.getAsJsonObject("stats").getAsJsonObject("minecraft:custom");
				ticks = custom.has("minecraft:play_time") ? custom.get("minecraft:play_time").getAsLong() : 0;
				deaths = custom.has("minecraft:deaths") ? custom.get("minecraft:deaths").getAsLong() : 0;
				mobs = custom.has("minecraft:mob_kills") ? custom.get("minecraft:mob_kills").getAsLong() : 0;
				players = custom.has("minecraft:player_kills") ? custom.get("minecraft:player_kills").getAsLong() : 0;
			} catch (Exception e) {
				return fail(c, "No stats saved for that player yet.");
			}
		}
		var text = String.format("%s: played %dh %dm, %d deaths, %d mobs killed, %d players killed", target.get().name(),
			ticks / 72000, ticks / 1200 % 60, deaths, mobs, players);
		c.getSource().sendSuccess(() -> Component.literal(text), false);
		return 1;
	}

	private static String dimName(String id) {
		return switch (id) {
			case "minecraft:overworld" -> "the Overworld";
			case "minecraft:the_nether" -> "the Nether";
			case "minecraft:the_end" -> "the End";
			default -> id;
		};
	}

	/** Chest view over PlayerData. Edits go straight into the live player, or into the save file on close. */
	static final class DataContainer implements Container {
		private static final ItemStack FILLER = Util.filler();
		private final PlayerData data;
		private final boolean ender;
		private final int[] layout;

		DataContainer(PlayerData data, boolean ender, int[] layout) {
			this.data = data;
			this.ender = ender;
			this.layout = layout;
		}

		@Override
		public int getContainerSize() {
			return layout.length;
		}

		@Override
		public boolean isEmpty() {
			return false;
		}

		@Override
		public ItemStack getItem(int i) {
			return layout[i] < 0 ? FILLER : data.get(ender, layout[i]);
		}

		@Override
		public ItemStack removeItem(int i, int count) {
			if (layout[i] < 0) return ItemStack.EMPTY;
			var cur = data.get(ender, layout[i]);
			var taken = cur.split(count);
			if (cur.isEmpty()) data.set(ender, layout[i], ItemStack.EMPTY);
			return taken;
		}

		@Override
		public ItemStack removeItemNoUpdate(int i) {
			if (layout[i] < 0) return ItemStack.EMPTY;
			var cur = data.get(ender, layout[i]);
			data.set(ender, layout[i], ItemStack.EMPTY);
			return cur;
		}

		@Override
		public void setItem(int i, ItemStack stack) {
			if (layout[i] >= 0) data.set(ender, layout[i], stack);
		}

		@Override
		public void setChanged() {}

		@Override
		public boolean stillValid(Player player) {
			return true;
		}

		@Override
		public void clearContent() {}
	}

	static final class Util {
		static ItemStack filler() {
			var s = new ItemStack(Items.GLASS_PANE);
			s.set(DataComponents.CUSTOM_NAME, Component.literal(" "));
			return s;
		}
	}
}
