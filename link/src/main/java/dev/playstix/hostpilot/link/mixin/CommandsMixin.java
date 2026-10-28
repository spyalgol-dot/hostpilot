package dev.playstix.hostpilot.link.mixin;

import com.mojang.brigadier.ParseResults;
import dev.playstix.hostpilot.link.Watch;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.Commands;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** Every command a player types, for the host's command log in the panel. */
@Mixin(Commands.class)
abstract class CommandsMixin {
	@Inject(method = "performCommand", at = @At("HEAD"))
	private void hostpilot$command(ParseResults<CommandSourceStack> parse, String command, CallbackInfo ci) {
		Watch.command(parse.getContext().getSource(), command);
	}
}
