/** Item detail and Acquisition tree before an item is picked. */
export function PickItem({ title, onItems }: { title: string; onItems: () => void }) {
  return (
    <div className="screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">{title}</h1>
        </div>
      </header>
      <div className="empty-state">
        <div className="empty-state-title">No item picked yet</div>
        <div className="empty-state-text">Pick one in Items, or click an item anywhere in the app.</div>
        <button type="button" className="btn" onClick={onItems}>
          Open Items
        </button>
      </div>
    </div>
  );
}
