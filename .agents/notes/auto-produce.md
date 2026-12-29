# Auto-produce (idea)

*Idea for later: right-click or `Alt`+key on a production building's unit auto-queues it whenever affordable and the queue is empty; only the last toggled unit is remembered.*

## Idea

- **Trigger:** Right-click or `Alt`+key (auto-cast toggle modifier + production slot key) on a unit in a production building toggles auto-produce on/off for that unit.
- **Single global target:** Only the last unit toggled is remembered across all buildings. Toggling a different unit (even in another building) replaces it; the previous building finishes what is currently in progress and does not requeue.
- **Queue rule:** Buys/queues the remembered unit whenever the player has enough resources, **only if the building's queue is empty** (keeps at most 1 in queue).
- **Toggle off:** Right-clicking or pressing `Alt`+key on the active auto-produce unit turns it off; the unit currently producing finishes and no new one is queued.
- **Lockstep note:** Must go through the game's own production command (`Battle.Request*`), never direct simulation writes.

## Test scenario (Adeptus Mechanicus)

1. Select HQ, right-click Datasmith → Datasmith starts producing, only 1 in queue.
2. Wait for Datasmith to finish → a new Datasmith gets queued automatically.
3. Select War Cohort Altar.
4. Press `Alt`+[unit 1 key] → Skitarii Rangers start producing; HQ's Datasmith finishes producing and does **not** requeue.
5. Right-click Rangers → Rangers finish producing and no new one gets queued.
