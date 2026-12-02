
                            f() {
                                vector v;
                                rotation r;
                                
                                float f = v.x++;
                                f = v.y;
                                f = v.z++;
                                
                                float f2 = r.s;
                                f2++;
                                f2 = r.x++;
                                r.y++;
                                r.z++;
                            }
                            default { state_entry() {} }
