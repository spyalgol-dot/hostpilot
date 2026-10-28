package dev.playstix.hostpilot.link.mixin;

import dev.playstix.hostpilot.link.Watch;
import java.util.Collection;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.network.chat.PlayerChatMessage;
import net.minecraft.server.commands.MsgCommand;
import net.minecraft.server.level.ServerPlayer;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** /msg, /tell and /w all end up here: a copy goes to the host's panel; delivery is untouched. */
@Mixin(MsgCommand.class)
abstract class MsgCommandMixin {
	@Inject(method = "sendMessage", at = @At("HEAD"))
	private static void hostpilot$whisper(CommandSourceStack source, Collection<ServerPlayer> targets, PlayerChatMessage message, CallbackInfo ci) {
		Watch.whisper(source, targets, message);
	}
}
