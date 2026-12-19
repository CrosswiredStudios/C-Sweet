# Scene sync for the long cut. One beat is .625 seconds.
def long_score(score):
    lead,notes=score
    notes[30:]=('Em As D G F Bm Em As '  # 77–97
                'D A Bm G Em As D6 A '   # 97–117
                'G A F Bm G A D6 D6 '    # 117–137
                'D6 D6 G D F Bm Em As '  # 137–157
                'G A Bm G D6 D6').split()
    lead.extend([(31,3,69),(32,1,74),(32,2,78),(33,1.5,74),(34,3,73),(35,2,66),
                 (36,1,67),(37,3,69),(38,1,74),(38,2,78),(38,3,81),
                 (43,1,69),(44,2,74),(45,3,76),(46,1.5,74),(47,2,73),
                 (48,2,69),(49,2,66),(50,.5,67),(50,1,71),(50,3.5,74),
                 (51,1,73),(51,2.5,76),(52,1,78),(52,1.5,81),(52,3,74),
                 (56,2.5,71),(57,1,69),(58,1.5,73),(59,2.5,74),(60,1,71),
                 (61,2,69),(62,2,67),(63,2,69),(64,3,74),(65,2,71),(66,2,69)])
    return lead,notes


def groove_bar(j):
    return j in {*range(6,9), *range(11,13), *range(15,23), *range(25,31),
                 *range(34,43), *range(45,53), *range(59,64)}


def cues(track,clink,tap,brush,lay,clock,tau,sin,np):
    # Pottery wheel under the first line. Switch to paper, keys and the welcome tone.
    t=clock(4.12)
    wave=(sin(tau*89*t)+.35*sin(tau*178*t))*(1+.18*sin(8*t))*np.sin(np.pi*t/t[-1])
    lay(track,2,wave,.017,.08)
    brush(2.13,3.3,.005,.1,width=62)
    for s in [6.31,7.92,10.19,12.04,16.52,18.39,19.72,39.92,47.32,50.22,57.9,
              63.72,64.57,70.93,76.02,79.22,84.45,86.07,91.49,93.29,94.3,
              116.61,120.81,122.55,124.88,145.95,147.12,152.26,154.43,155.42,156.4,162.26]:
        tap(s,66,.046,.12)
    for s in [9.86,11.6,15.91,52.05,60.33,67.35,74.4,85.59,96.86,118.12,140.55,153.46,160.64]:
        brush(s,.45,.011,-.16,width=8)
    clink(19.64,74);clink(19.83,81)
    for i,n in enumerate([57,62,66,69,62,66,69,74]):
        tap(39.76+.093*i,n,.089,(i-3.5)/7)
    # Camera and photo selection.
    tap(63.24,57,.11);tap(63.341,62,.097);brush(63.21,.13,.042,.1,width=3)
    for i in range(3):tap(67.57+i*.29,[67,71,74][i],.068,(i-1)/3)
    # Each handoff gets its own ceramic pitch.
    for s,n,p in [(100.68,69,-.55),(101.86,74,-.55),(103.56,78,0),(105.58,81,0),
                  (106.54,83,.57),(108.28,86,0)]:
        clink(s-.068,n,.051,p)
    for s in [110.6,110.81]:
        t=clock(.17)
        lay(track,s,(sin(2*tau*86*t)+.42*sin(3*tau*86*t))*np.sin(np.pi*t/t[-1])**1.6,.089,-.28)
    clink(110.89,81,.054);clink(111.03,86,.032)
    clink(118.07,76,.038);clink(118.22,81,.039)
    clink(125.54,78,.067);clink(125.68,81,.056);clink(125.87,86,.054)
    clink(128.04,81,.053,-.3);clink(128.22,86,.069,-.3);brush(127.84,.94,.013,-.25,width=49)
    for i,dt in enumerate([.46,2.34,3.07,4.28,4.77,5.26,5.75,6.24]):
        tap(128.05+dt,55+i,.051,.18)
        clink(128.03+dt,[67,69,73,74,76,78,81,86][i],.064,(i-3)/11)
    for i in range(8):brush(131.42+i*.95,3,.0032,.19*(-1)**i,width=79)
    tap(137.56,57,.029,-.12)
    clink(141,74,.042);clink(141.22,81,.036)
    clink(152.31,76,.045);clink(152.51,81,.042)
    clink(162.33,78,.057);clink(162.48,81,.047)
    clink(170.97,74,.086);clink(171.43,81,.082,.16)


def caption(entries,line,stop,next_start):
    # Keep the speaker label with the first clause, and wrap at spoken pauses.
    speaker=line['speaker'].split(' ')[0]
    who={'VO':'Narrator','Elena Marquez':'Elena, marketing','Elena Morales':'Elena, tax prep'}.get(line['speaker'],speaker)
    start=line['start']
    words=line['words']
    prefix='['+who+'] '
    end=min(stop+.27,next_start-.032)
    splits={'M02a':('social media,',3.53),'M03b':('an agent',2.37),
            'M04a':('team!',1.83),'M06a':('once?',2.12),'M09a':('site,',1.37),
            'M10a':('photos?',2.05),'M12a':('vessel,”',2.83),'M23a':('season.',1.65),
            'M24a':('permission,',1.40),'M25a':('records.',3.56)}
    parts=[(start,end,prefix+words)]
    if line['id'] in splits:
        key,delta=splits[line['id']]
        i=words.index(key)+len(key)
        parts=[(start,start+delta,prefix+words[:i]),(start+delta,end,words[i:].strip())]
    for a,b,txt in parts:
        if len(txt)>43:
            i=min([i for i,t in enumerate(txt) if t==' ' and i>txt.find(']')+1],
                  key=lambda n:abs(n-len(txt)/2)-(6 if txt[n-1] in '.?!,' else 0))
            txt=txt[:i]+'\n'+txt[i+1:]
        entries.append((a,b,txt))
