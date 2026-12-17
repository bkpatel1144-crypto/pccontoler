package app.officesight.agent

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.List
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Send
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay

/**
 * One thing the employee allows.
 * [popup]: Android shows its own Allow / Don't allow question (asked straight away in the guide).
 * Otherwise Android only offers a switch in Settings: [hint] says which one, and the app comes back by itself once it is on.
 */
class Perm(
    val id: String,
    val icon: ImageVector,
    val title: String,
    val why: String,
    val done: Boolean,
    val popup: Boolean,
    val hint: String = "",
    val switchLabel: String = "OfficeSight",
    val ask: () -> Unit,
)

object PermIcons {
    val notifications = Icons.Filled.Notifications
    val viewing = Icons.Filled.PlayArrow
    val battery = Icons.Filled.Refresh
    val lock = Icons.Filled.Lock
    val files = Icons.Filled.Send
    val report = Icons.Filled.List
    val control = Icons.Filled.Build
}

private val Green = Color(0xFF15803D)

/** The first-run guide: one permission per screen, the way phone apps usually ask. */
@Composable
fun PermissionGuide(perms: List<Perm>, onClose: () -> Unit) {
    val skipped = remember { mutableStateListOf<String>() }
    val autoAsked = remember { mutableStateListOf<String>() }
    val current = perms.firstOrNull { !it.done && it.id !in skipped }
    val index = if (current == null) perms.size else perms.indexOf(current)

    // Ask Android's own question as soon as its step shows (once per step; "Allow" asks again).
    LaunchedEffect(current?.id) {
        val p = current ?: return@LaunchedEffect
        if (p.popup && p.id !in autoAsked) { delay(450); autoAsked += p.id; p.ask() }
    }

    Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 16.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
            Lens(28)
            Spacer(Modifier.width(10.dp))
            Text(if (current == null) "All set" else "Step ${index + 1} of ${perms.size}",
                style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.weight(1f))
            if (current != null) TextButton(onClick = onClose) { Text("Later") }
        }
        Dots(perms, current?.id, skipped)

        AnimatedContent(
            targetState = current,
            transitionSpec = { (slideInHorizontally { it / 3 } + fadeIn()) togetherWith (slideOutHorizontally { -it / 3 } + fadeOut()) },
            contentKey = { it?.let { p -> p.id + p.title } ?: "done" },
            modifier = Modifier.weight(1f).fillMaxWidth(),
            label = "step",
        ) { p ->
            if (p == null) AllSet(perms, onClose) else StepPage(p, onAllow = p.ask, onSkip = { skipped += p.id })
        }
    }
}

@Composable
private fun Dots(perms: List<Perm>, currentId: String?, skipped: List<String>) {
    Row(Modifier.fillMaxWidth().padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        perms.forEach { p ->
            val color = when {
                p.done -> Green
                p.id == currentId -> MaterialTheme.colorScheme.onSurface
                p.id in skipped -> MaterialTheme.colorScheme.outline
                else -> MaterialTheme.colorScheme.outlineVariant
            }
            Box(Modifier.weight(1f).height(4.dp).background(color, RoundedCornerShape(2.dp)))
        }
    }
}

@Composable
private fun StepPage(p: Perm, onAllow: () -> Unit, onSkip: () -> Unit) {
    Column(Modifier.fillMaxSize()) {
        Column(
            Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(top = 40.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Surface(shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = Modifier.size(84.dp)) {
                Box(contentAlignment = Alignment.Center) { Icon(p.icon, null, modifier = Modifier.size(38.dp)) }
            }
            Text(p.title, style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center,
                modifier = Modifier.semantics { heading() })
            Text(p.why, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, textAlign = TextAlign.Center)
            if (!p.popup) SwitchPreview(p)
        }
        Button(onClick = onAllow, modifier = Modifier.fillMaxWidth().height(52.dp)) { Text(if (p.popup) "Allow" else "Turn on") }
        TextButton(onClick = onSkip, modifier = Modifier.fillMaxWidth().padding(top = 4.dp)) { Text("Not now") }
    }
}

/** What the employee will see in Settings, with the switch flipping on, so they know exactly what to tap. */
@Composable
private fun SwitchPreview(p: Perm) {
    val t = rememberInfiniteTransition(label = "switch")
    val phase by t.animateFloat(0f, 1f, infiniteRepeatable(tween(2400, easing = LinearEasing), RepeatMode.Restart), label = "phase")
    Surface(shape = RoundedCornerShape(18.dp), border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
        color = MaterialTheme.colorScheme.surface, modifier = Modifier.fillMaxWidth().padding(top = 8.dp)) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text("In Settings", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Row(verticalAlignment = Alignment.CenterVertically) {
                Lens(30)
                Spacer(Modifier.width(12.dp))
                Text(p.switchLabel, fontWeight = FontWeight.Medium, modifier = Modifier.weight(1f))
                Switch(checked = phase > 0.4f, onCheckedChange = null)
            }
            Text(p.hint, style = MaterialTheme.typography.bodyMedium)
            Text("You come back here by yourself once it is on.", style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
private fun AllSet(perms: List<Perm>, onClose: () -> Unit) {
    val left = perms.count { !it.done }
    Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
        Column(Modifier.weight(1f).fillMaxWidth().padding(top = 64.dp), horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(16.dp)) {
            Box(Modifier.size(84.dp).background(if (left == 0) Green else MaterialTheme.colorScheme.surfaceVariant, CircleShape), contentAlignment = Alignment.Center) {
                Icon(Icons.Filled.CheckCircle, null, tint = if (left == 0) Color.White else MaterialTheme.colorScheme.onSurface, modifier = Modifier.size(44.dp))
            }
            Text(if (left == 0) "OfficeSight is ready" else "Almost ready", style = MaterialTheme.typography.headlineSmall,
                fontWeight = FontWeight.SemiBold, modifier = Modifier.semantics { heading() })
            Text(if (left == 0) "Everything is allowed. You can close the app; OfficeSight keeps running."
                else "$left ${if (left == 1) "step was" else "steps were"} skipped. You can allow ${if (left == 1) "it" else "them"} any time from the OfficeSight home screen.",
                style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, textAlign = TextAlign.Center)
        }
        Button(onClick = onClose, modifier = Modifier.fillMaxWidth().height(52.dp)) { Text("Done") }
    }
}
