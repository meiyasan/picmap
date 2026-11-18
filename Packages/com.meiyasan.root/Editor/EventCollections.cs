using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;
using Event = RootView.Physics.Event;

namespace RootView.EditorTools
{
    /// <summary>The player bar's menu of the event's collections: <see cref="EventCollections"/> as a <see cref="GenericMenu"/>.</summary>
    public static class CollectionMenu
    {
        /// <summary>A menu of the collections, grouped by part, each a tick; a part's own line switches the whole part, "only" keeps it alone.</summary>
        public static GenericMenu Of(Event e, EventFilter filter)
        {
            var menu = new GenericMenu();
            List<EventCollections.Group> groups = EventCollections.Groups(e, filter);
            if (groups.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("No collections in the event shown"));
                return menu;
            }
            void Changed()
            {
                EventFilter.NotifyChanged();
                SceneView.RepaintAll();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
            menu.AddItem(new GUIContent("All on"), false, () => { filter.HiddenCollections.Clear(); Changed(); });
            menu.AddItem(new GUIContent("All off"), false, () => { foreach (EventCollections.Group g in groups) EventCollections.Set(filter, g, false); Changed(); });
            menu.AddSeparator(string.Empty);
            foreach (EventCollections.Group group in groups)
            {
                string part = group.Title;
                if (group.Entries.Count > 1 || group.Part.Length > 0)
                {
                    EventCollections.Group g = group;
                    menu.AddItem(new GUIContent(part + "/All of " + part), g.AllOn(filter), () => { EventCollections.Set(filter, g, !g.AllOn(filter)); Changed(); });
                    menu.AddItem(new GUIContent(part + "/Only " + part), false, () => { EventCollections.Only(filter, groups, g); Changed(); });
                    menu.AddSeparator(part + "/");
                }
                foreach (EventCollections.Entry entry in group.Entries)
                {
                    string name = entry.Name;
                    bool on = !filter.HiddenCollections.Contains(name);
                    menu.AddItem(new GUIContent(part + "/" + EventCollections.Describe(entry).Replace("   ", "   (") + ")"), on, () => { EventCollections.Set(filter, name, !on); Changed(); });
                }
            }
            return menu;
        }
    }
}
