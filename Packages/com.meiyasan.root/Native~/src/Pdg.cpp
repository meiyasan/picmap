// The particle table, from the ROOT that is installed.
//
// Charges here are in units of |e| (ROOT stores them in thirds), masses in GeV, lifetimes in
// seconds. RootView uses this for stepping (charge, mass), style rules (name, class) and legends.
#include "Commands.h"
#include "Output.h"

#include <TROOT.h>
#if RB_HAS_PDG
#include <TDatabasePDG.h>
#include <THashList.h>
#include <TParticlePDG.h>
#endif

namespace rb {

int CmdPdg(const Args &)
{
#if !RB_HAS_PDG
   Fail("this ROOT has no EG library (TDatabasePDG); the particle table is unavailable");
#else
   TDatabasePDG *db = TDatabasePDG::Instance();
   // The table is read lazily; ParticleList() is null until something asks for a particle.
   if (!db->ParticleList())
      db->ReadPDGTable();
   const THashList *list = db->ParticleList();
   if (!list)
      Fail("TDatabasePDG has no particle list (pdg_table.txt missing from this ROOT install?)");

   Json particles = Json::array();
   TIter next(list);
   while (auto *p = dynamic_cast<TParticlePDG *>(next())) {
      particles.push_back(Json{
         {"pdg", p->PdgCode()},
         {"name", p->GetName()},
         {"charge", p->Charge() / 3.0},
         {"mass", p->Mass()},
         {"width", p->Width()},
         {"lifetime", p->Lifetime()},
         {"stable", p->Stable()},
         {"class", p->ParticleClass()},
         {"spin", p->Spin()},
      });
   }

   Json out;
   out["ok"] = true;
   out["rootVersion"] = gROOT->GetVersion();
   out["count"] = particles.size();
   out["units"] = Json{{"charge", "e"}, {"mass", "GeV"}, {"lifetime", "s"}};
   out["particles"] = particles;
   Emit(out);
   return 0;
#endif
}

} // namespace rb
