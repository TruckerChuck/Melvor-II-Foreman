import { useMemo } from "react";
import type { EdgeRole, IndexEdge, ItemSummary } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { EdgeRow } from "../components/EdgeRow";
import { DropTable } from "../components/DropTable";
import { EquipmentPanel, FoodPanel, ToolbeltPanel } from "../components/EquipmentPanel";
import { EffectText } from "../components/EffectText";
import { useNavigation } from "../data/Navigation";
import { formatFound, formatNumber, formatOwned, formatPrice } from "../lib/format";
import { useItemDetail } from "../data/GameDataContext";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { newGoalId } from "../data/planStore";

const ROLE_LABELS: Record<EdgeRole, string> = {
  produces: "Produces",
  rewards: "Rewards",
  consumes: "Consumes",
  requires: "Requires",
  drops: "Drops",
  sells: "Sells",
  unlocks: "Unlocks",
  equips: "Equips",
  other: "Other",
};

const ROLE_ORDER: EdgeRole[] = [
  "produces",
  "drops",
  "rewards",
  "sells",
  "consumes",
  "requires",
  "equips",
  "unlocks",
  "other",
];

interface SkillEdgeGroup {
  skillName: string;
  skillIcon?: string;
  edges: IndexEdge[];
}

interface RoleEdgeGroup {
  role: EdgeRole;
  skillGroups: SkillEdgeGroup[];
}

function groupEdges(edges: IndexEdge[]): RoleEdgeGroup[] {
  const byRole = new Map<EdgeRole, Map<string, IndexEdge[]>>();

  for (const edge of edges) {
    const skillName = edge.skill?.name ?? "General";
    let bySkill = byRole.get(edge.role);
    if (!bySkill) {
      bySkill = new Map<string, IndexEdge[]>();
      byRole.set(edge.role, bySkill);
    }
    const list = bySkill.get(skillName);
    if (list) list.push(edge);
    else bySkill.set(skillName, [edge]);
  }

  return [...byRole.entries()]
    .sort((left, right) => ROLE_ORDER.indexOf(left[0]) - ROLE_ORDER.indexOf(right[0]))
    .map(([role, bySkill]) => ({
      role,
      skillGroups: [...bySkill.entries()]
        .sort((left, right) => left[0].localeCompare(right[0]))
        .map(([skillName, skillEdges]) => ({ skillName, skillIcon: skillEdges[0]?.skill?.icon, edges: skillEdges })),
    }));
}

interface EdgeSectionProps {
  title: string;
  description: string;
  groups: RoleEdgeGroup[];
  emptyText: string;
}

function EdgeSection({ title, description, groups, emptyText }: EdgeSectionProps) {
  const edgeCount = groups.reduce(
    (total, group) =>
      total + group.skillGroups.reduce((sum, skillGroup) => sum + skillGroup.edges.length, 0),
    0,
  );

  return (
    <section className="panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">{title}</h2>
          <p className="panel-subtitle">{description}</p>
        </div>
        <span className="panel-count">{formatNumber(edgeCount)}</span>
      </header>
      <div className="panel-body">
        {edgeCount === 0 ? (
          <p className="empty-inline">{emptyText}</p>
        ) : (
          groups.map((group) => (
            <div className="role-group" key={group.role}>
              <h3 className="role-title">{ROLE_LABELS[group.role]}</h3>
              {group.skillGroups.map((skillGroup) => (
                <div className="skill-group" key={`${group.role}-${skillGroup.skillName}`}>
                  <h4 className="skill-title">
                    {skillGroup.skillIcon ? <ItemIcon icon={skillGroup.skillIcon} name={skillGroup.skillName} size={16} /> : null}
                    {skillGroup.skillName}
                  </h4>
                  {skillGroup.edges.map((edge, index) => (
                    <EdgeRow edge={edge} key={`${group.role}-${skillGroup.skillName}-${edge.source.type}:${edge.source.id}-${index}`} />
                  ))}
                </div>
              ))}
            </div>
          ))
        )}
      </div>
    </section>
  );
}

export interface ItemDetailScreenProps {
  item: ItemSummary;
  onShowTree: () => void;
  onBack: () => void;
}

export function ItemDetailScreen({ item, onShowTree, onBack }: ItemDetailScreenProps) {
  const { detail: loaded, error } = useItemDetail(item.id, item.type);
  const { openItem } = useNavigation();
  // Until the detail arrives, show the summary with empty sections.
  const detail = loaded ?? { ...item, sources: [], uses: [] };
  const isPet = detail.type === "Pet";
  const sourceGroups = useMemo(() => groupEdges(detail.sources), [detail.sources]);
  const useGroups = useMemo(() => groupEdges(detail.uses), [detail.uses]);

  return (
    <div className="screen detail-screen">
      <div className="detail-toolbar">
        <button type="button" className="btn btn--ghost" onClick={onBack}>
          ← Back to items
        </button>
        <span className="detail-id">{item.id}</span>
      </div>

      <div className="detail-scroll">
        <header className="detail-header">
          <div className="detail-icon-wrap">
            <ItemIcon icon={item.icon} name={item.name} size={80} />
          </div>

          <div className="detail-heading">
            <div className="detail-eyebrow">{isPet ? "Pet" : item.category}</div>
            <h1 className="detail-title">{item.name}</h1>
            {detail.description ? <p className="detail-description">{detail.description}</p> : null}
            <div className="detail-facts" data-help="detail.facts">
              {isPet ? (
                <span className="fact">
                  <span className="fact-label">Obtained</span>
                  <strong className={item.found ? "fact-value--good" : "fact-value--bad"}>
                    {item.found ? "Yes" : "No"}
                  </strong>
                </span>
              ) : (
                <>
                  <span className="fact">
                    <span className="fact-label">Owned</span>
                    <strong>{formatOwned(item.owned)}</strong>
                  </span>
                  <span className="fact">
                    <span className="fact-label">Sell price</span>
                    <strong>{formatPrice(item.sellsFor)}</strong>
                  </span>
                  <span className="fact">
                    <span className="fact-label">Found</span>
                    <strong className={item.found === false ? "fact-value--bad" : item.found ? "fact-value--good" : ""}>
                      {formatFound(item.found)}
                    </strong>
                  </span>
                </>
              )}
              {detail.cycleGroup !== undefined ? (
                <span className="fact fact--cycle" title={`Strongly connected production group #${detail.cycleGroup}`}>
                  ↻ Part of a production cycle
                </span>
              ) : null}
            </div>
          </div>

          <div className="detail-actions">
            {!isPet ? (
              <button type="button" className="btn btn--primary" data-help="detail.tree" onClick={onShowTree}>
                Show acquisition tree
              </button>
            ) : null}
            {!isPet ? (
              <AddToPlanButton
                label="+ Plan: get this"
                title="A goal to get one of this item (change the amount in the Planner)"
                goals={() => [{ id: newGoalId(), kind: "item", item: item.id, quantity: 1, useBank: true }]}
              />
            ) : null}
          </div>
        </header>

        {detail.equipment ? <EquipmentPanel equipment={detail.equipment} /> : null}
        {detail.toolbelt ? <ToolbeltPanel toolbelt={detail.toolbelt} /> : null}
        {detail.food ? <FoodPanel food={detail.food} /> : null}
        {detail.pet ? <PetPanel how={detail.pet.how} effects={detail.pet.effects} /> : null}

        {detail.contents ? (
          <section className="panel contents-panel">
            <header className="panel-head">
              <div>
                <h2 className="panel-title">Contains</h2>
                <p className="panel-subtitle">
                  Each opening rolls once on this table and always gives the guaranteed items. Click an item to open it.
                </p>
              </div>
              <span className="panel-count">{detail.contents.length}</span>
            </header>
            <div className="panel-body">
              <DropTable drops={detail.contents} onOpenItem={openItem} average perLabel="opening" />
            </div>
          </section>
        ) : null}

        {!isPet ? (
          <div className="detail-sections">
            {detail.quests ? (
              <section className="panel item-quests">
                <header className="panel-head">
                  <h2 className="panel-title">For quests</h2>
                </header>
                <ul className="panel-body">
                  {detail.quests.map((q, i) => (
                    <li key={i} className={q.done ? "is-done" : undefined}>
                      <ObjectRefChip objectRef={q.quest} /> <span>{q.text}</span>
                      {q.done ? <span className="live-sub"> (done)</span> : null}
                    </li>
                  ))}
                </ul>
              </section>
            ) : null}
            <EdgeSection
              title="How to get it"
              description="Every way the game gives this item, with where to find it."
              groups={sourceGroups}
              emptyText={loaded ? "No known way to obtain this item." : (error ?? "Loading…")}
            />
            <EdgeSection
              title="Used in"
              description="Recipes, actions, and equipment slots that consume it."
              groups={useGroups}
              emptyText={loaded ? (detail.quests ? "Only quests use this item." : "Nothing uses this item yet.") : (error ?? "Loading…")}
            />
          </div>
        ) : null}
      </div>
    </div>
  );
}

function PetPanel({ how, effects }: { how?: string; effects: import("../api/types").EffectLine[] }) {
  return (
    <section className="panel pet-panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">Pet</h2>
          <p className="panel-subtitle">{how ? `Obtained: ${how}` : "A companion pet."}</p>
        </div>
      </header>
      <div className="panel-body">
        {effects.length > 0 ? (
          <ul className="effect-list">
            {effects.map((e, i) => (
              <li key={i}>
                <EffectText line={e} />
              </li>
            ))}
          </ul>
        ) : (
          <p className="empty-inline">No bonuses.</p>
        )}
      </div>
    </section>
  );
}
